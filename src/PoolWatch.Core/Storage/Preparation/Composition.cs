namespace PoolWatch.Core.Storage.Preparation;

public sealed record PreparationCategoryTotal(string Purpose, ulong? Bytes, bool Partial, bool SharedStore);
public sealed record PreparationObservedSegment(string Purpose, ulong Bytes);
public sealed record PreparationDriveComposition(char DriveLetter, PreparationVolumeCapacity? Capacity,
    PreparationCategoryTotal[] Categories, PreparationObservedSegment[] Segments, bool ExceedsCapacity);
public sealed record PreparationComposition(PreparationDriveComposition[] Drives, bool Partial);

/// <summary>Composes committed contributions. Root owners resolve overlaps before measurement.</summary>
public static class Composition
{
    public static PreparationComposition Of(PreparationRun run)
    {
        if (run.Machine is not { } machine) return new([], Partial: true);

        var plan = run.Plan.ToDictionary(root => root.Id, StringComparer.Ordinal);
        var results = run.Results.Where(root => root.Drive.HasValue && root.Reason != RootReason.Duplicate)
            .ToLookup(root => root.Drive!.Value);
        var drives = new PreparationDriveComposition[machine.Volumes.Count];
        for (int i = 0; i < drives.Length; i++)
        {
            var volume = machine.Volumes[i];
            var groups = results[volume.DriveLetter].Where(root => plan[root.Id].Phase != PreparationPhase.Markers)
                .GroupBy(root => plan[root.Id].Purpose, StringComparer.Ordinal)
                .OrderBy(category => category.Key, StringComparer.Ordinal);
            drives[i] = ForDrive(volume, groups, plan);
        }
        return new(drives, run.Partial);
    }

    private static PreparationDriveComposition ForDrive(PreparationVolumeFact volume,
        IEnumerable<IGrouping<string, RootResult>> groups, Dictionary<string, RootPlan> plan)
    {
        var categories = new List<PreparationCategoryTotal>();
        var segments = new List<PreparationObservedSegment>();
        bool overflow = false;
        ulong total = 0;
        foreach (var group in groups)
        {
            ulong? bytes = null;
            bool sumOverflow = false, partial = false, sharedStore = false;
            foreach (var root in group)
            {
                partial |= root.Status != RootStatus.Complete && root.Reason != RootReason.Absent;
                sharedStore |= plan[root.Id].SharedStore;
                if (root.Bytes is not { } size || sumOverflow) continue;
                ulong previous = bytes.GetValueOrDefault();
                sumOverflow = (ulong)size > ulong.MaxValue - previous;
                bytes = sumOverflow ? null : previous + (ulong)size;
            }
            categories.Add(new(group.Key, bytes, partial || sumOverflow, sharedStore));
            overflow |= sumOverflow;
            if (bytes is not > 0) continue;
            segments.Add(new(group.Key, bytes.Value));
            if (bytes.Value <= ulong.MaxValue - total) total += bytes.Value;
            else overflow = true;
        }

        var capacity = volume.Capacity;
        bool comparable = capacity is { TotalBytes: > 0 } && capacity.FreeBytes <= capacity.TotalBytes &&
            capacity.AvailableBytes == capacity.FreeBytes;
        bool exceeds = comparable && (overflow || total > capacity!.TotalBytes);
        bool fitsWithFree = comparable && !exceeds && total <= capacity!.TotalBytes - capacity.FreeBytes;
        return new(volume.DriveLetter, capacity, [.. categories], fitsWithFree ? [.. segments] : [], exceeds);
    }
}
