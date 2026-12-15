using System.Text.Json.Serialization;

namespace PoolWatch.Core.Storage.Preparation;

public enum PreparationPhase { Drives, Harnesses, Temporary, Markers, Caches, Compose, Consistency }
public enum PreparationStatus { Deferred, Running, Paused, Measured, Checked, Cancelled }
public enum HarnessEvidence { Unknown, Verified, Trace, RecentWrite, Absent }
public sealed record HarnessFact(string Id, HarnessEvidence Evidence, bool ExpectedAbsent, bool NoReadableLocation)
{
    [JsonRequired] public bool EvidenceGap { get; init; }
}
public sealed record RootPlan(string Id, PreparationPhase Phase, int Depth, string Purpose)
{
    public string? HarnessId { get; init; }
    public bool SharedStore { get; init; }
    public bool Bounded { get; init; }
}

/// <summary>Only catalogue identifiers and observations cross the disk boundary. No expanded paths.</summary>
public sealed record PreparationRun(Guid RunId, DateTimeOffset Started, string Revision, string Digest,
    RootPlan[] Plan, PreparationStatus Status, PreparationPhase Phase, PreparationPause Pause,
    long ActiveMs, long Entries, PreparationLimit Limit, RootResult[] Results, HarnessFact[] Harnesses)
{
    public PreparationMachineFacts? Machine { get; init; }
    public DateTimeOffset? Completed { get; init; }
    public bool Conservative { get; init; }
    public bool NotifiedPause { get; init; }
    public bool NotifiedComplete { get; init; }
    public long PausedMs { get; init; }
    public DateTimeOffset? PausedAt { get; init; }
    public string? ScopeDigest { get; init; }
    public string[] InFlight { get; init; } = [];
    public long ReservedEntries { get; init; }
    public long ReservedMs { get; init; }
    public bool ObservingFacts { get; init; }
    public long UnobservedEntries { get; init; }
    public long UnobservedMs { get; init; }

    [JsonIgnore] public bool Finished => Status is PreparationStatus.Measured or PreparationStatus.Checked;
    [JsonIgnore] public Coverage Coverage => Coverage.Of(Results, Entries - UnobservedEntries, ActiveMs - UnobservedMs, Limit);
    [JsonIgnore] public bool Partial => Limit != PreparationLimit.None || Machine?.VolumeListUnavailable != false ||
        Results.Any(r => r.Status != RootStatus.Complete && r.Reason is not (RootReason.Absent or RootReason.Duplicate)) ||
        Harnesses.Any(h => h.Evidence == HarnessEvidence.Unknown || h.EvidenceGap);

    public static PreparationRun Begin(Guid id, DateTimeOffset now, string revision, string digest, RootPlan[] plan) =>
        new(id, now, revision, digest, plan, PreparationStatus.Running, PreparationPhase.Drives, PreparationPause.None,
            0, 0, PreparationLimit.None, [], []);

    // An interrupted root has no committed contribution. Charge its reserved allowance before retrying.
    public PreparationRun Recover(PreparationLimit limit = PreparationLimit.Interrupted) => !ObservingFacts && InFlight.Length == 0 ? this : this with
    {
        Entries = Entries + ReservedEntries, ActiveMs = ActiveMs + ReservedMs,
        UnobservedEntries = UnobservedEntries + ReservedEntries, UnobservedMs = UnobservedMs + ReservedMs,
        ObservingFacts = false,
        Results = [.. Results, .. InFlight.Select(id => RootResult.Skip(id, RootReason.Interrupted) with
            { Status = RootStatus.Interrupted, Limit = limit })],
        InFlight = [], ReservedEntries = 0, ReservedMs = 0
    };

    public bool Valid()
    {
        if (RunId == Guid.Empty || Started.Offset != TimeSpan.Zero || !Identifier(Revision) || !Hash(Digest) ||
            (ScopeDigest is not null && !Hash(ScopeDigest)) ||
            !Enum.IsDefined(Status) || !Enum.IsDefined(Phase) || !Enum.IsDefined(Pause) || !Enum.IsDefined(Limit) ||
            (Status == PreparationStatus.Paused) != (Pause != PreparationPause.None) ||
            Finished != Completed.HasValue || (Completed is { } end && end < Started) ||
            (Finished && (Machine is null || Phase is not (PreparationPhase.Compose or PreparationPhase.Consistency))) ||
            ActiveMs is < 0 or > 60_000 || Entries is < 0 or > 2_000_000 || PausedMs < 0 ||
            ReservedMs < 0 || ReservedMs > 60_000 - ActiveMs || ReservedEntries < 0 || ReservedEntries > 2_000_000 - Entries ||
            Plan is not { Length: <= 384 } || Results is not { Length: <= 384 } ||
            InFlight is not { Length: <= 2 } || Harnesses is not { Length: <= 128 } ||
            UnobservedEntries < 0 || UnobservedEntries > Entries || UnobservedMs < 0 || UnobservedMs > ActiveMs ||
            (ObservingFacts && (InFlight.Length != 0 || Phase is not (PreparationPhase.Drives or PreparationPhase.Harnesses))) ||
            (!ObservingFacts && InFlight.Length == 0 && (ReservedMs != 0 || ReservedEntries != 0)) ||
            (Status == PreparationStatus.Running && Phase == PreparationPhase.Consistency) ||
            ((ObservingFacts || InFlight.Length > 0) && (Status != PreparationStatus.Running ||
                Entries < 2_000_000 && ReservedEntries == 0 || ActiveMs < 60_000 && ReservedMs == 0)))
            return false;

        var remaining = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plan in Plan)
            if (plan is null || !Identifier(plan.Id) || !remaining.Add(plan.Id) || !Enum.IsDefined(plan.Phase) ||
                plan.Depth is < 0 or > 6 || !Identifier(plan.Purpose) ||
                (plan.HarnessId is not null && !Identifier(plan.HarnessId))) return false;
        if (Machine is not null)
        {
            if (Machine.Volumes is not { Count: <= 26 }) return false;
            var letters = new HashSet<char>();
            foreach (var v in Machine.Volumes)
                if (v is null || !char.IsAsciiLetterUpper(v.DriveLetter) || !letters.Add(v.DriveLetter) ||
                    !Enum.IsDefined(v.DriveKind) || !Enum.IsDefined(v.FileSystem) || !Enum.IsDefined(v.Sizing) ||
                    !Enum.IsDefined(v.Reason) || v.ClusterBytes is <= 0 ||
                    (v.DiskGroup is char group && !char.IsAsciiLetterUpper(group))) return false;
        }
        long accounted = 0;
        foreach (var root in Results)
        {
            if (root is null || !remaining.Remove(root.Id) || !Enum.IsDefined(root.Status) || !Enum.IsDefined(root.Reason) ||
                !Enum.IsDefined(root.Limit) || root.Status == RootStatus.Pending ||
                root.Drive is { } drive && !char.IsAsciiLetterUpper(drive) ||
                root.ActiveMs is < 0 or > 60_000 || root.Entries is < 0 or > 2_000_000 ||
                (root.Status is RootStatus.Skipped or RootStatus.Interrupted) && (root.Bytes is not null || root.Markers is not null) ||
                root.Status == RootStatus.Interrupted && (root.Reason != RootReason.Interrupted || root.Limit == PreparationLimit.None || root.Entries != 0) ||
                root.Bytes < 0 || root.Markers is < 0 or > 2_000_000 || root.SkippedLinks < 0 || root.OfflineEntries < 0 ||
                !ValidLargestSeen(root))
                return false;
            accounted += root.Entries;
        }
        var tools = new HashSet<string>(StringComparer.Ordinal);
        return accounted <= Entries - UnobservedEntries && (!Finished || remaining.Count == 0) && InFlight.All(remaining.Remove) &&
            Harnesses.All(h => h is not null && Identifier(h.Id) && Enum.IsDefined(h.Evidence) && tools.Add(h.Id));
    }

    private static bool ValidLargestSeen(RootResult root)
    {
        if (root.LargestSeen is not { Length: <= 5 } || (root.Bytes is null && root.LargestSeen.Length != 0)) return false;
        long bytes = root.Bytes ?? 0, entries = root.Entries;
        foreach (var child in root.LargestSeen)
        {
            if (child.Bytes < 0 || child.Bytes > bytes || child.Entries < 0 || child.Entries > entries) return false;
            bytes -= child.Bytes;
            entries -= child.Entries;
        }
        return true;
    }

    private static bool Identifier(string? id) => id is { Length: > 0 and <= 100 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or ':');
    private static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
