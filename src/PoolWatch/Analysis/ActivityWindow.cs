using PoolWatch.Core.History;
using PoolWatch.Core.Services;

namespace PoolWatch.Analysis;

/// <summary>Checks the existing sample times only when a visible page asks about background activity.</summary>
internal readonly record struct ActivityWindow(long Latest, bool HasPair, bool Ready)
{
    private const long Minute = 60_000;
    public static long MaxGap(double sampleSeconds) =>
        (long)Math.Max(30_000, Math.Min(3 * sampleSeconds, sampleSeconds + 30) * 1000);

    /// <summary>Called under the history lock. A single reading after sleep cannot give a current CPU rate.</summary>
    public static ActivityWindow Of(History history, long now, long maxGap)
    {
        var raw = history.Ms;
        if (raw.Count == 0 || now < raw[^1] || now - raw[^1] > maxGap) return default;

        long latest = raw[^1], previous = latest;
        for (int i = raw.Count - 2; i >= 0; i--)
        {
            if (previous <= raw[i] || previous - raw[i] > maxGap) return new(latest, previous < latest, false);
            previous = raw[i];
            if (latest - previous >= 30 * Minute) return new(latest, true, true);
        }

        // Raw history can be as short as five minutes. Older points are timestamped at the start of
        // their minute, so compare whole-minute gaps and ignore the overlap with the raw readings.
        previous -= previous % Minute;
        long gap = ((maxGap + Minute - 1) / Minute) * Minute;
        for (int i = history.Minutes.Count - 1; i >= 0; i--)
        {
            long at = history.Minutes[i].Ms;
            if (at >= previous) continue;
            if (previous - at > gap) break;
            previous = at;
            if (latest - previous >= 30 * Minute) return new(latest, true, true);
        }
        return new(latest, raw.Count > 1 || previous < latest - latest % Minute, false);
    }

    public List<HeavyProcess> Busy(ProcessCostHistory costs)
    {
        if (!Ready) return [];
        // Compare against the latest fresh sample. With five-minute sampling the current wall time
        // can be more than two minutes past the last observation even while the app is still active.
        lock (costs) return costs.Heavy(TimeSpan.FromMilliseconds(Latest), TimeSpan.FromMinutes(30), 0.5);
    }
}
