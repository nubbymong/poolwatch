namespace PoolWatch.Core.Storage.Preparation;

public enum PreparationLimit { None, Entries, Time, Memory, Queue, PathBytes, Children, Depth, Interrupted, Wildcards }
public enum RootStatus { Pending, Complete, Partial, Skipped, Interrupted }
public enum RootReason
{
    None, Absent, Denied, Unsafe, Offline, Reparse, Unavailable, Unsupported, Duplicate, Failed, Unknown,
    NotApproved, Limit, InvalidLength, Excluded, Changed, Interrupted, Moved, Unreadable, Deferred
}
public enum PreparationPause { None, User, Pressure, Sleep, Exiting, SaveFailed, Changed }

/// <summary>One of the largest first-level children seen. Directory names stay in memory only.</summary>
public readonly record struct PreparationChildSize(long Bytes, long Entries);

/// <summary>Each contribution and its coverage cross the checkpoint boundary together.</summary>
public sealed record RootResult(string Id, char? Drive, RootStatus Status, RootReason Reason,
    PreparationLimit Limit, long Entries, long? Bytes, int? Markers, bool UsedFallback,
    int SkippedLinks, int OfflineEntries, int NativeError, long ActiveMs)
{
    public PreparationChildSize[] LargestSeen { get; init; } = [];
    public bool CrossCategoryOverlap { get; init; }

    public static RootResult Skip(string id, RootReason reason, char? drive = null) =>
        new(id, drive, RootStatus.Skipped, reason, PreparationLimit.None, 0, null, null, false, 0, 0, 0, 0);
}

public sealed record Coverage(int Attempted, int Complete, int Partial, int Skipped, int Interrupted, long Entries,
    long ActiveMs, PreparationLimit Limit)
{
    public static Coverage Of(IEnumerable<RootResult> roots, long entries, long activeMs, PreparationLimit limit)
    {
        int complete = 0, partial = 0, skipped = 0, interrupted = 0, unattempted = 0;
        foreach (var root in roots)
        {
            switch (root.Status)
            {
                case RootStatus.Complete: complete++; break;
                case RootStatus.Partial: partial++; break;
                case RootStatus.Skipped:
                    skipped++;
                    if (root.Reason == RootReason.Limit && root.Limit != PreparationLimit.None && root.Entries == 0) unattempted++;
                    break;
                case RootStatus.Interrupted: interrupted++; break;
            }
        }
        return new(complete + partial + skipped + interrupted - unattempted, complete, partial, skipped, interrupted, entries, activeMs, limit);
    }
}
