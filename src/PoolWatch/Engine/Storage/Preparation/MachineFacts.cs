using PoolWatch.Core.Setup;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal interface IPreparationVolumeSource
{
    uint? LogicalDriveMask();
    string? DriveMapping(char letter);
    PreparationDriveKind GetDriveType(string root);
    PreparationVolumeCapacity? ReadCapacity(string root);
    (string Name, uint Flags)? ReadFileSystem(string root);
    (uint Sectors, uint Bytes)? ReadClusterGeometry(string root);
}

/// <summary>Collects bounded volume metadata after the preparation run starts.</summary>
internal sealed class MachineFacts(IPreparationVolumeSource source)
{
    public MachineFacts() : this(WindowsPreparationVolumeSource.Instance) { }

    public PreparationMachineFacts Read(EnvironmentFacts? cached = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        uint? drives = source.LogicalDriveMask();
        cancellationToken.ThrowIfCancellationRequested();
        if (drives is null) return new([], VolumeListUnavailable: true);

        var volumes = new List<PreparationVolumeFact>();
        var observations = new Dictionary<string, PreparationVolumeFact>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < 26; index++)
        {
            if ((drives.Value & (1u << index)) == 0) continue;
            char letter = (char)('A' + index);
            cancellationToken.ThrowIfCancellationRequested();
            string? mapping = source.DriveMapping(letter);
            cancellationToken.ThrowIfCancellationRequested();
            if (VolumeClassifier.FixedDeviceRoot(mapping) is not { } root)
            {
                var kind = VolumeClassifier.ExcludedMappingKind(mapping);
                volumes.Add(Excluded(letter, kind, kind == PreparationDriveKind.Unknown
                    ? PreparationVolumeReason.UnverifiedMapping : PreparationVolumeReason.ExcludedDriveType));
                continue;
            }

            if (!observations.TryGetValue(root, out var observation))
            {
                observation = ReadVolume(letter, root, cancellationToken);
                observations.Add(root, observation);
            }
            volumes.Add(WithDevDriveEvidence(observation with { DriveLetter = letter }, cached));
        }

        return new(volumes.AsReadOnly(), VolumeListUnavailable: false);
    }

    private PreparationVolumeFact ReadVolume(char letter, string root, CancellationToken cancellationToken)
    {
        var kind = source.GetDriveType(root);
        cancellationToken.ThrowIfCancellationRequested();
        if (kind != PreparationDriveKind.Fixed)
            return Excluded(letter, kind, PreparationVolumeReason.ExcludedDriveType);

        var capacity = source.ReadCapacity(root);
        cancellationToken.ThrowIfCancellationRequested();
        var information = source.ReadFileSystem(root);
        cancellationToken.ThrowIfCancellationRequested();
        var fileSystem = VolumeClassifier.FileSystem(information?.Name);
        var reason = information.HasValue ? PreparationVolumeReason.None : PreparationVolumeReason.FileSystemUnavailable;
        var sizing = PreparationVolumeSizing.NotMeasured;
        long? clusterBytes = null;
        switch (fileSystem)
        {
            case PreparationFileSystem.Ntfs:
            case PreparationFileSystem.ReFs:
                sizing = PreparationVolumeSizing.LogicalLength;
                break;
            case PreparationFileSystem.ExFat:
            case PreparationFileSystem.Fat32:
                clusterBytes = VolumeClassifier.ClusterBytes(source.ReadClusterGeometry(root));
                cancellationToken.ThrowIfCancellationRequested();
                if (clusterBytes.HasValue) sizing = PreparationVolumeSizing.AllocationEstimate;
                else reason = PreparationVolumeReason.ClusterGeometryUnavailable;
                break;
            default:
                if (information.HasValue) reason = PreparationVolumeReason.UnsupportedFileSystem;
                break;
        }

        bool? isDevDrive = fileSystem is PreparationFileSystem.Unknown or PreparationFileSystem.ReFs ? null : false;
        return new(letter, kind, fileSystem, sizing, reason, capacity, information?.Flags, clusterBytes,
            DiskGroup: null, IsDevDrive: isDevDrive, DevDriveTrusted: null);
    }

    private static PreparationVolumeFact Excluded(char letter, PreparationDriveKind kind, PreparationVolumeReason reason) =>
        new(letter, kind, PreparationFileSystem.Unknown, PreparationVolumeSizing.NotMeasured, reason,
            Capacity: null, FileSystemFlags: null, ClusterBytes: null, DiskGroup: null, IsDevDrive: null, DevDriveTrusted: null);

    private static PreparationVolumeFact WithDevDriveEvidence(PreparationVolumeFact volume, EnvironmentFacts? cached)
    {
        // Setup keeps only letters and file systems as volume identifiers. Use matching Dev Drive evidence for display.
        if (volume.FileSystem != PreparationFileSystem.ReFs || cached is null || cached.VolumesNotRead) return volume;
        string root = volume.DriveLetter + ":\\";
        var matches = cached.Volumes.Take(32)
            .Where(fact => string.Equals(fact.Root, root, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1 || VolumeClassifier.FileSystem(matches[0].FileSystem) != PreparationFileSystem.ReFs)
            return volume;
        var fact = matches[0];
        return volume with { IsDevDrive = fact.IsDevDrive, DevDriveTrusted = fact.IsDevDrive == true ? fact.Trusted : null };
    }
}
