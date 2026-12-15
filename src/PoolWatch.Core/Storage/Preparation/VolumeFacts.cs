namespace PoolWatch.Core.Storage.Preparation;

public enum PreparationDriveKind { Unknown, Offline, Removable, Fixed, Network, Optical, RamDisk }
public enum PreparationFileSystem { Unknown, Ntfs, ReFs, ExFat, Fat32 }
public enum PreparationVolumeSizing { NotMeasured, LogicalLength, AllocationEstimate }
public enum PreparationVolumeReason
{
    None,
    UnverifiedMapping,
    ExcludedDriveType,
    FileSystemUnavailable,
    UnsupportedFileSystem,
    ClusterGeometryUnavailable,
}

/// <summary>
/// A single Windows capacity observation. Total and available bytes are for the caller and can be quota-limited.
/// Free bytes describe the volume. Under a quota, free bytes may exceed the caller's total.
/// </summary>
public sealed record PreparationVolumeCapacity(ulong TotalBytes, ulong FreeBytes, ulong AvailableBytes);

/// <summary>Volume evidence for one drive letter. Missing observations are null.</summary>
public sealed record PreparationVolumeFact(
    char DriveLetter,
    PreparationDriveKind DriveKind,
    PreparationFileSystem FileSystem,
    PreparationVolumeSizing Sizing,
    PreparationVolumeReason Reason,
    PreparationVolumeCapacity? Capacity,
    uint? FileSystemFlags,
    long? ClusterBytes,
    char? DiskGroup,
    bool? IsDevDrive,
    bool? DevDriveTrusted)
{
    public bool WindowsSystem { get; init; }
}

/// <summary>The machine observation contains at most 26 unique drive letters, in order.</summary>
public sealed record PreparationMachineFacts(IReadOnlyList<PreparationVolumeFact> Volumes, bool VolumeListUnavailable);
