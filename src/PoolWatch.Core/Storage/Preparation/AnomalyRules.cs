namespace PoolWatch.Core.Storage.Preparation;

public enum PreparationCheckId { C1, C2, C3, C4, C5, C6 }

public sealed record PreparationAnomalies(IReadOnlyList<PreparationCheckId> Findings, int ConfirmedHarnessesWithUnknownSize);

/// <summary>Checks only the observations in the selected report. This never rereads the machine.</summary>
public static class AnomalyRules
{
    public static PreparationAnomalies Check(PreparationRun run, bool totalsShownAsComplete = false)
    {
        var findings = new List<PreparationCheckId>();
        var measured = PreparationCheckEvidence.Measured(run);
        var totals = PreparationCheckEvidence.BytesByDrive(measured);
        var capacities = run.Machine?.Volumes.ToLookup(v => v.DriveLetter);
        var signals = PreparationCheckEvidence.SignalsFor(run);
        if (signals.CrossCategoryOverlaps > 0 ||
            totals.Any(row => capacities?[row.Drive].Any(v =>
                v.Capacity is { TotalBytes: > 0 } capacity && capacity.FreeBytes <= capacity.TotalBytes &&
                capacity.AvailableBytes == capacity.FreeBytes && row.Bytes > capacity.TotalBytes) == true))
            findings.Add(PreparationCheckId.C1);

        if (signals.VerifiedHarnessesWithAbsentLocations > 0)
            findings.Add(PreparationCheckId.C2);

        if (signals.InvalidLengths > 0 ||
            totals.Any(row => row.Bytes > ulong.MaxValue))
            findings.Add(PreparationCheckId.C4);

        if (totalsShownAsComplete && (run.Partial || run.Results.Any(r => r.Limit != PreparationLimit.None)))
            findings.Add(PreparationCheckId.C5);

        if (signals.ReadFailuresWithoutReason > 0)
            findings.Add(PreparationCheckId.C6);

        return new(findings.AsReadOnly(), UnknownHarnessSizes(run));
    }

    private static int UnknownHarnessSizes(PreparationRun run)
    {
        var expected = run.Plan.Where(plan => plan.HarnessId is not null &&
            plan.Phase is PreparationPhase.Temporary or PreparationPhase.Caches)
            .ToLookup(plan => plan.HarnessId, StringComparer.Ordinal);
        var measured = run.Results.Where(root => root.Bytes is >= 0).Select(root => root.Id)
            .ToHashSet(StringComparer.Ordinal);
        return run.Harnesses.Count(h => h.Evidence == HarnessEvidence.Verified &&
            (expected.Contains(h.Id) ? !expected[h.Id].Any(plan => measured.Contains(plan.Id)) : h.NoReadableLocation));
    }
}

internal static class PreparationCheckEvidence
{
    internal enum Category { WindowsTemporary, ToolTemporary, Temporary, Cache, DiskImage, Other }

    internal sealed record Measure(Category Category, RootResult Result);
    internal sealed record DriveBytes(char Drive, Category Category, UInt128 Bytes);
    internal sealed record Gap(RootStatus Status, RootReason Reason, PreparationLimit Limit, int Count);
    internal sealed record Summary(Coverage Roots, bool Partial, bool VolumeListUnavailable, int FallbackRoots,
        long SkippedLinks, long OfflineEntries);
    internal sealed record HarnessCount(HarnessEvidence Evidence, int Count);
    internal sealed record Signals(int CrossCategoryOverlaps, int VerifiedHarnessesWithAbsentLocations,
        int InvalidLengths, int ReadFailuresWithoutReason);

    internal static Signals SignalsFor(PreparationRun run) => new(
        run.Results.Count(r => r.CrossCategoryOverlap),
        run.Harnesses.Count(h => h.Evidence == HarnessEvidence.Verified && h.ExpectedAbsent),
        run.Results.Count(r => r.Reason == RootReason.InvalidLength || r.Bytes < 0),
        run.Results.Count(r => r.Reason == RootReason.None && (r.NativeError != 0 ||
            r.Status == RootStatus.Skipped || r.Status == RootStatus.Partial && r.Limit == PreparationLimit.None)));


    internal static Measure[] Measured(PreparationRun run)
    {
        var plans = run.Plan.ToLookup(p => p.Id, StringComparer.Ordinal);
        return run.Results.Select(r => new Measure(CategoryFor(plans[r.Id].FirstOrDefault()), r)).ToArray();
    }

    private static Category CategoryFor(RootPlan? plan) => plan?.Purpose switch
    {
        "WindowsTemporary" => Category.WindowsTemporary,
        "ToolTemporary" => Category.ToolTemporary,
        "Cache" => Category.Cache,
        "DiskImage" => Category.DiskImage,
        _ => plan?.Phase switch
        {
            PreparationPhase.Temporary => Category.Temporary,
            PreparationPhase.Caches => Category.Cache,
            _ => Category.Other
        }
    };

    internal static IEnumerable<DriveBytes> BytesByDrive(IEnumerable<Measure> measured) =>
        measured.Where(m => m.Result.Drive.HasValue && m.Result.Bytes >= 0)
            .GroupBy(m => (Drive: m.Result.Drive!.Value, m.Category))
            .OrderBy(g => g.Key.Drive).ThenBy(g => g.Key.Category)
            .Select(g => new DriveBytes(g.Key.Drive, g.Key.Category, SumBytes(g)));

    internal static UInt128 SumBytes(IEnumerable<Measure> measures)
    {
        UInt128 bytes = 0;
        foreach (var measure in measures)
            bytes += (ulong)measure.Result.Bytes!.Value;
        return bytes;
    }

    internal static ulong? DisplayBytes(UInt128 bytes) => bytes <= ulong.MaxValue ? (ulong)bytes : null;

    internal static Gap[] Gaps(PreparationRun run) => run.Results
        .Where(r => r.Status != RootStatus.Complete || r.Reason != RootReason.None || r.Limit != PreparationLimit.None)
        .GroupBy(r => (r.Status, r.Reason, r.Limit))
        .OrderBy(g => g.Key.Status).ThenBy(g => g.Key.Reason).ThenBy(g => g.Key.Limit)
        .Select(g => new Gap(g.Key.Status, g.Key.Reason, g.Key.Limit, g.Count())).ToArray();

    internal static long? MarkerTotal(PreparationRun run) => run.Results.Any(r => r.Markers.HasValue)
        ? run.Results.Sum(r => (long)r.Markers.GetValueOrDefault()) : null;

    internal static Summary CoverageFor(PreparationRun run) => new(run.Coverage,
        run.Partial || run.Results.Any(r => r.Limit != PreparationLimit.None),
        run.Machine?.VolumeListUnavailable != false, run.Results.Count(r => r.UsedFallback),
        run.Results.Sum(r => (long)r.SkippedLinks), run.Results.Sum(r => (long)r.OfflineEntries));

    internal static HarnessCount[] Harnesses(PreparationRun run) => run.Harnesses.GroupBy(h => h.Evidence)
        .OrderBy(g => g.Key).Select(g => new HarnessCount(g.Key, g.Count())).ToArray();
}
