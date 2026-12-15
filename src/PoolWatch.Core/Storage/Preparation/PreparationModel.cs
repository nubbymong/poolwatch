using System.Globalization;

namespace PoolWatch.Core.Storage.Preparation;

public sealed record PreparationBlock<T>(string Title, string Summary, T[] Rows)
{
    public int VisibleRows { get; init; } = Rows.Length;
    public T[] Leading => Rows[..Math.Min(5, VisibleRows)];
    public int Remaining => Math.Max(0, VisibleRows - 5);
}

public sealed record PreparationBar(ulong TotalBytes, ulong FreeBytes, PreparationObservedSegment[] Segments);
public sealed record PreparationDriveRow(char DriveLetter, string Label, string Value, string Coverage, string Source,
    string Caveat, PreparationBar? Bar);
public sealed record PreparationHarnessRow(string Id, string Value, string Coverage, string Source);
public sealed record PreparationSpaceRow(string Label, char? DriveLetter, string Value, string Coverage, string Source, string Caveat);
public sealed record PreparationRepositoryRow(string Label, char? DriveLetter, string Value, string Coverage, string Source, string Caveat);
public sealed record PreparationOverview(DateTimeOffset Date, string Revision, PreparationBlock<PreparationDriveRow> Drives,
    PreparationBlock<PreparationHarnessRow> Harnesses, PreparationBlock<PreparationSpaceRow> Space,
    PreparationBlock<PreparationRepositoryRow> Repositories, PreparationSpaceRow[] SpaceDetails);

/// <summary>Builds a dated, path-free view using only recorded observations.</summary>
public static class PreparationModel
{
    private const string Missing = "Not measured";
    private const string DirectorySource = "Directory entries from approved locations.";
    private const string MarkerSource = "Git markers in approved locations.";
    private const string MarkerCaveat = "A .git file or folder identifies a repository or worktree location. The count covers the locations checked.";
    private const string StoreCaveat = "Shared stores can report the same storage at several file names.";
    private static readonly (string Purpose, string Label)[] SpaceCategories =
        [("WindowsTemporary", "Windows temporary files"), ("ToolTemporary", "Tool temporary files"), ("Cache", "Caches")];

    private sealed record Observation(RootPlan Plan, RootResult? Result);

    public static PreparationOverview Build(PreparationRun run)
    {
        var results = run.Results.ToDictionary(root => root.Id, StringComparer.Ordinal);
        var observations = run.Plan.Select(plan => new Observation(plan, results.GetValueOrDefault(plan.Id)))
            .Where(item => item.Result?.Reason != RootReason.Duplicate).ToArray();
        var volumes = (run.Machine?.Volumes ?? []).Where(volume => char.IsAsciiLetterUpper(volume.DriveLetter))
            .OrderBy(volume => volume.DriveLetter).ToArray();
        var volumeByLetter = volumes.ToDictionary(volume => volume.DriveLetter);
        var composition = Composition.Of(run).Drives.ToDictionary(drive => drive.DriveLetter);
        var drives = volumes.Select(volume => Drive(volume, composition[volume.DriveLetter],
            observations.Where(item => item.Result?.Drive == volume.DriveLetter))).ToArray();

        var (space, details) = Space(observations, volumeByLetter);
        int withCapacity = volumes.Count(volume => volume.Capacity is not null);
        string driveSummary = run.Machine?.VolumeListUnavailable != false ? "Drive list unavailable." : volumes.Length switch
        {
            0 => "No drives listed.",
            1 => withCapacity == 1 ? "Capacity recorded for 1 drive." : "Drive capacity unavailable.",
            _ => $"Capacity recorded for {Number(withCapacity)} of {Number(volumes.Length)} drives."
        };
        var driveBlock = new PreparationBlock<PreparationDriveRow>("Drives", driveSummary, drives);
        return new(run.Completed ?? run.Started, SafeIdentifier(run.Revision) ? run.Revision : "Unknown", driveBlock,
            Harnesses(run.Harnesses), space, Repositories(observations), details);
    }

    private static PreparationDriveRow Drive(PreparationVolumeFact volume, PreparationDriveComposition composition,
        IEnumerable<Observation> observed)
    {
        var rows = observed.Where(item => IsSpaceCategory(item.Plan.Purpose)).ToArray();
        var capacity = volume.Capacity;
        bool knownSizing = volume.Sizing != PreparationVolumeSizing.NotMeasured;
        string value = knownSizing && capacity is not null ? $"{Bytes(capacity.FreeBytes)} free" : Missing;
        if (knownSizing && capacity is { TotalBytes: > 0 } && capacity.AvailableBytes == capacity.FreeBytes &&
            capacity.FreeBytes <= capacity.TotalBytes)
            value = $"{Bytes(capacity.TotalBytes)} total   ·   {Bytes(capacity.TotalBytes - capacity.FreeBytes)} used   ·   {value}";
        string coverage = knownSizing && rows.Length > 0 ? SpaceCoverage(rows, ByteSum(rows).HasValue) : Missing;
        if (rows.Length == 0 && knownSizing && capacity is not null) coverage = "Capacity only";
        string source = capacity is null ? "Volume capacity unavailable from Windows." : "Windows volume capacity and free space.";
        string caveat = VolumeCaveat(volume);
        if (composition.ExceedsCapacity) caveat += " Observed file lengths exceed the reported capacity.";
        string label = DriveLabel(volume.DriveLetter) + (volume.WindowsSystem ? "   Windows system" : "");
        return new(volume.DriveLetter, label, value, coverage, source, caveat, Bar(volume, composition));
    }

    private static PreparationBar? Bar(PreparationVolumeFact volume, PreparationDriveComposition composition)
    {
        var capacity = volume.Capacity;
        if (capacity is not { TotalBytes: > 0 } || capacity.AvailableBytes != capacity.FreeBytes ||
            capacity.FreeBytes > capacity.TotalBytes) return null;

        ulong available = capacity.TotalBytes - capacity.FreeBytes;
        var segments = new List<PreparationObservedSegment>();
        foreach (var (purpose, _) in SpaceCategories)
        {
            var category = composition.Categories.FirstOrDefault(item => item.Purpose == purpose);
            if (category?.Bytes is not > 0) continue;
            ulong bytes = category.Bytes.Value;
            if (bytes > available) return new(capacity.TotalBytes, capacity.FreeBytes, []);
            available -= bytes;
            segments.Add(new(purpose, bytes));
        }
        return new(capacity.TotalBytes, capacity.FreeBytes, [.. segments]);
    }

    private static PreparationBlock<PreparationHarnessRow> Harnesses(IEnumerable<HarnessFact> facts)
    {
        var items = facts.Where(harness => SafeIdentifier(harness.Id)).OrderBy(harness => HarnessOrder(harness.Evidence))
            .ThenBy(harness => harness.Id, StringComparer.Ordinal).ToArray();
        int verified = items.Count(harness => harness.Evidence == HarnessEvidence.Verified);
        int traces = items.Count(harness => harness.Evidence is HarnessEvidence.Trace or HarnessEvidence.RecentWrite);
        var rows = items.Select(harness => new PreparationHarnessRow(harness.Id, HarnessValue(harness.Evidence),
            harness.EvidenceGap ? "Some locations were unreadable" :
                harness.Evidence == HarnessEvidence.Unknown ? "Unknown" : "Checked locations", "Known tool markers and installation evidence."))
            .ToArray();
        string summary = items.Length == 0 || items.All(h => h.Evidence == HarnessEvidence.Unknown)
            ? Missing : $"{Number(verified)} verified, {Number(traces)} possible {(traces == 1 ? "trace" : "traces")}.";
        return new("Coding tools", summary, rows)
        {
            VisibleRows = verified + traces,
        };
    }

    private static (PreparationBlock<PreparationSpaceRow> Block, PreparationSpaceRow[] Details) Space(
        Observation[] observations, Dictionary<char, PreparationVolumeFact> volumes)
    {
        var rows = new List<PreparationSpaceRow>();
        var details = new List<PreparationSpaceRow>();
        int measuredCategories = 0;
        foreach (var (purpose, label) in SpaceCategories)
        {
            var category = observations.Where(item => item.Plan.Purpose == purpose).ToArray();
            char[] drives = category.Where(item => item.Result?.Drive is not null)
                .Select(item => item.Result!.Drive!.Value).Distinct().Order().ToArray();
            char? drive = drives.Length == 1 ? drives[0] : null;
            ulong? bytes = ByteSum(category);
            if (bytes is not null) measuredCategories++;
            string source = drives.Length > 1
                ? DirectorySource + " " + string.Join(", ", drives.Select(DriveLabel)) + "." : DirectorySource;
            rows.Add(new(label, drive, Bytes(bytes), SpaceCoverage(category, bytes.HasValue), source, Caveat(category, drive)));
            foreach (var group in category.GroupBy(item => item.Result?.Drive).OrderBy(group => group.Key))
            {
                var groupItems = group.ToArray();
                ulong? groupBytes = ByteSum(groupItems);
                details.Add(new(label, group.Key, Bytes(groupBytes), SpaceCoverage(groupItems, groupBytes.HasValue),
                    DirectorySource, Caveat(groupItems, group.Key)));
            }
        }

        foreach (var group in observations.Where(item => item.Plan.Purpose == "DiskImage")
            .GroupBy(item => (HarnessId: item.Plan.HarnessId, Drive: item.Result?.Drive)))
        {
            string label = group.Key.HarnessId switch { "wsl" => "WSL virtual disk", "docker" => "Docker virtual disk", _ => "Virtual disk" };
            string caveat = group.Key.HarnessId == "wsl" ? "Virtual disk length. Space used inside Linux is outside this measurement."
                : "Virtual disk length as reported by Windows.";
            var items = group.ToArray();
            ulong? bytes = ByteSum(items);
            details.Add(new(label, group.Key.Drive, Bytes(bytes), SpaceCoverage(items, bytes.HasValue), "Named virtual disk files.", caveat));
        }

        string summary = measuredCategories switch
        {
            0 => Missing,
            1 => "Observed amounts for one category.",
            _ => $"Observed amounts for {Number(measuredCategories)} categories.",
        };
        return (new("Observed space", summary, [.. rows]), [.. details]);

        string Caveat(Observation[] items, char? drive)
        {
            string caveat = drive is { } letter && volumes.TryGetValue(letter, out var volume)
                ? VolumeCaveat(volume) : "Observed sizes use the measurement for each file system.";
            return items.Any(item => item.Plan.SharedStore) ? $"{caveat} {StoreCaveat}" : caveat;
        }
    }

    private static PreparationBlock<PreparationRepositoryRow> Repositories(Observation[] observations)
    {
        var locations = observations.Where(item => item.Plan.Phase == PreparationPhase.Markers).ToArray();
        var rows = locations.GroupBy(item => item.Result?.Drive).OrderBy(group => group.Key).Select(group =>
        {
            var items = group.ToArray();
            long? count = MarkerCount(items);
            return new PreparationRepositoryRow("Git markers", group.Key, MarkerText(count), SpaceCoverage(items, count.HasValue), MarkerSource, MarkerCaveat);
        }).ToArray();
        if (rows.Length == 0) rows = [new("Git markers", null, Missing, Missing, MarkerSource, MarkerCaveat)];
        return new("Repositories and worktrees", MarkerText(MarkerCount(locations)), rows);
    }

    private static ulong? ByteSum(IEnumerable<Observation> observations)
    {
        ulong? result = null;
        foreach (var item in observations)
        {
            if (item.Result?.Bytes is not >= 0) continue;
            ulong bytes = (ulong)item.Result.Bytes.Value;
            ulong before = result.GetValueOrDefault();
            if (bytes > ulong.MaxValue - before) return null;
            result = before + bytes;
        }
        return result;
    }

    private static long? MarkerCount(IEnumerable<Observation> observations)
    {
        long? count = null;
        foreach (var item in observations)
            if (item.Result?.Markers is >= 0) count = count.GetValueOrDefault() + item.Result.Markers.Value;
        return count;
    }

    private static string SpaceCoverage(IEnumerable<Observation> observations, bool measured) => !measured ? Missing :
        observations.Any(item => item.Result?.Status != RootStatus.Complete && item.Result?.Reason != RootReason.Absent)
            ? "Partial coverage" : "Measured within scope";

    private static bool IsSpaceCategory(string purpose) => purpose is "WindowsTemporary" or "ToolTemporary" or "Cache";
    private static string DriveLabel(char letter) => letter + ":";
    private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string Bytes(ulong? bytes) => bytes is { } size
        ? $"{size.ToString("N0", CultureInfo.InvariantCulture)} {(size == 1 ? "byte" : "bytes")}" : Missing;
    private static string MarkerText(long? count) => count is { } markers ? $"{Number(markers)} {(markers == 1 ? "marker" : "markers")}" : Missing;

    private static bool SafeIdentifier(string id) => id.Length is > 0 and <= 100 &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_');

    private static string VolumeCaveat(PreparationVolumeFact volume) => volume switch
    {
        { Reason: PreparationVolumeReason.ClusterGeometryUnavailable } => "Windows cluster size unavailable.",
        { FileSystem: PreparationFileSystem.Ntfs } => "Space used by file lengths. Files kept in more than one place are counted at each name.",
        { FileSystem: PreparationFileSystem.ReFs } => "Space used by file lengths. Copied files that share storage are counted twice.",
        { FileSystem: PreparationFileSystem.ExFat or PreparationFileSystem.Fat32 } => "Estimated space on disk, including rounding to the cluster size.",
        { Reason: PreparationVolumeReason.UnsupportedFileSystem } => "This file system is outside the measurement scope.",
        { DriveKind: PreparationDriveKind.Optical or PreparationDriveKind.Removable or PreparationDriveKind.Network }
            => "This type of drive is outside the measurement scope.",
        _ => "Windows file system information unavailable.",
    };

    private static int HarnessOrder(HarnessEvidence evidence) => evidence switch
    {
        HarnessEvidence.Verified => 0,
        HarnessEvidence.Trace or HarnessEvidence.RecentWrite => 1,
        HarnessEvidence.Unknown => 2,
        _ => 3,
    };

    private static string HarnessValue(HarnessEvidence evidence) => evidence switch
    {
        HarnessEvidence.Verified => "Verified installation",
        HarnessEvidence.Trace or HarnessEvidence.RecentWrite => "Possible trace",
        HarnessEvidence.Absent => "Absent from checked locations",
        _ => "Unknown",
    };
}
