using PoolWatch.Core.Cache;
using PoolWatch.Core.Detection;
using PoolWatch.Core.Incidents;
using PoolWatch.Core.Model;
using PoolWatch.Core.Services;
using PoolWatch.Core.Setup;
using PoolWatch.Core.TokenGuard;
using PoolWatch.Analysis;
using PoolWatch.Engine;

namespace PoolWatch.Ui;

internal static partial class OverviewReader
{
    /// <summary>Uses the sampler's existing in-memory readings and the separately supplied ledger summary.</summary>
    public static OverviewFacts Read(SetupContext context, OverviewChanges? changes, bool advanced)
    {
        var analysis = context.Analysis;
        var diagnostics = analysis.Diagnostics;
        var settings = context.Live.Running;
        var now = Moment.Now();
        var clears = diagnostics.Cache.History();
        var lastClear = clears.LastOrDefault(clear => clear.Done);
        var guard = diagnostics.Guard;
        var (token, tokenAlert) = TokenStatus(settings.TokenGuardEnabled, context.Shell.TokenProtectionLost,
            guard.Checking, guard.LiveTimeout, guard.WorkaroundWanted, guard.State?.Result,
            context.Recommendations.LeakTestNow, context.Probe.Last?.TokenLeak);
        var activity = diagnostics.BackgroundActivity(analysis.History);
        long freshMs = ActivityWindow.MaxGap(settings.SampleIntervalSeconds);
        long? pool = null, change = null;
        string? alert = null;
        (DateTime At, string Text)? lastIncident = null;
        bool fresh = false;
        lock (analysis.History.SyncRoot)
        {
            var history = analysis.History;
            if (history.Count > 0 && now.Ms - history.Ms[^1] <= freshMs)
            {
                fresh = true;
                var totals = UiData.Totals(history, clears);
                pool = totals.Total;
                if (totals.MeasuringUtc is null && HasPoolWindow(history.Ms, freshMs))
                    change = totals.Change10Min;
            }

            foreach (var incident in analysis.Incidents.Open)
            {
                if (incident.Kind == IncidentKind.NonPagedTotal)
                    alert = "Non-paged pool is high";
                else if (incident.Kind == IncidentKind.Growth)
                    alert ??= "Kernel pool growth detected";
                lastIncident = Newer(lastIncident, IncidentOpened(incident));
            }

            foreach (var incident in analysis.Incidents.Closed)
                lastIncident = Newer(lastIncident, IncidentOpened(incident));
        }

        var signals = new OverviewSignals
        {
            Ram = fresh ? UiData.MemoryNow(analysis) : null,
            PoolBytes = pool,
            PoolChange = change,
            ShortHistory = settings.RawHistoryMinutes <= 10,
            MemoryAlert = alert,
            AutoClear = AutoClearStatus(diagnostics.Cache.Next(now).Kind, diagnostics.Cache.HelperStatus),
            TokenProtection = token,
            TokenAlert = tokenAlert,
            LastClear = lastClear is null ? null : (lastClear.TimeUtc, ClearResult(lastClear)),
            LastIncident = lastIncident,
            CpuFraction = activity.Cpu,
            HasProcessWindow = activity.Ready,
            BusyProcesses = activity.Busy,
            ProfileWaiting = diagnostics.Services.WaitingAtStart is not null,
            ProfileConfigured = ProfileAtStart.Pick(settings.ServiceProfiles).Profile is not null,
        };
        return Build(signals, changes, advanced, now.Utc);
    }

    // Rely on consecutive sampler readings; elapsed time alone would treat time asleep as observed activity.
    internal static bool HasPoolWindow(IReadOnlyList<long> stamps, long maxGapMs)
    {
        if (stamps.Count < 2) return false;
        long latest = stamps[^1];
        for (int i = stamps.Count - 1; i > 0; i--)
        {
            if (stamps[i] <= stamps[i - 1] || stamps[i] - stamps[i - 1] > maxGapMs) return false;
            if (latest - stamps[i - 1] >= 10 * 60_000) return true;
        }

        return false;
    }

    private static string AutoClearStatus(NextClearKind kind, CacheHelper.Status? status) => kind switch
    {
        NextClearKind.Running => "Measuring a cache clear",
        NextClearKind.Off => "Automatic cache clear off",
        NextClearKind.OwnTask => "Auto clear paused for your task",
        NextClearKind.Experiment => "Auto clear paused for experiment",
        NextClearKind.NotElevated => "Auto clear needs administrator rights",
        _ => status is null ? "Auto clear awaiting status" : "Automatic cache clear on",
    };

    internal static (string Status, bool Alert) TokenStatus(bool enabled, bool lost, bool checking, uint? timeout,
        bool wanted, GuardResult? result, LeakVerdict? test, TokenLeakStatus? cached)
    {
        if (lost) return ("Token protection needed", true);
        if (!enabled)
            return test == LeakVerdict.Leak || test is null && cached == TokenLeakStatus.Leaks
                ? ("Token leak detected · guard off", true) : ("Token guard off", false);
        if (checking) return ("Checking token protection", false);
        if (timeout is 0) return ("Token protection active", false);
        if (wanted)
            return timeout is null ? ("Token protection unverified", false) : ("Token protection needed", true);
        if (result is GuardResult.CleanOnce or GuardResult.Fixed && timeout is not null)
            return ("Token workaround not needed", false);
        return ("Token protection unverified", false);
    }

    private static string ClearResult(ClearRecord clear) => clear.Error is not null ? "Last cache clear failed"
        : clear.Freed <= 0 ? "Last clear measured no pool reduction" : $"Last clear freed {Fmt.Bytes(clear.Freed)} of pool";

    private static (DateTime At, string Text) IncidentOpened(Incident incident) => (incident.OpenedUtc, incident.Kind switch
    {
        IncidentKind.Capture => "Performance capture opened",
        IncidentKind.Release => "Memory release recorded",
        _ => "Memory incident opened",
    });
}
