using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal static class VolumeClassifier
{
    /// <summary>Converts a vetted DOS mapping to a local device root, independent of the drive letter.</summary>
    internal static string? FixedDeviceRoot(string? mapping) =>
        StorageDiscoveryDisk.IsVolumeDevice(mapping) ? @"\\?\GLOBALROOT" + mapping + "\\" : null;

    internal static PreparationDriveKind ExcludedMappingKind(string? mapping)
    {
        if (mapping is null) return PreparationDriveKind.Unknown;
        if (IsRedirector(mapping, @"\Device\LanmanRedirector") || IsRedirector(mapping, @"\Device\Mup") ||
            IsRedirector(mapping, @"\Device\WebDavRedirector")) return PreparationDriveKind.Network;
        if (IsNumberedDevice(mapping, @"\Device\CdRom")) return PreparationDriveKind.Optical;
        if (IsNumberedDevice(mapping, @"\Device\Floppy")) return PreparationDriveKind.Removable;
        return PreparationDriveKind.Unknown;
    }

    private static bool IsRedirector(string mapping, string target) =>
        mapping.Equals(target, StringComparison.OrdinalIgnoreCase) ||
        (mapping.Length > target.Length && mapping[target.Length] == '\\' &&
         mapping.StartsWith(target, StringComparison.OrdinalIgnoreCase));

    private static bool IsNumberedDevice(ReadOnlySpan<char> mapping, string prefix)
    {
        if (!mapping.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        ReadOnlySpan<char> number = mapping[prefix.Length..];
        return number.Length is >= 1 and <= 8 && number.IndexOfAnyExceptInRange('0', '9') < 0;
    }

    internal static PreparationFileSystem FileSystem(string? name)
    {
        if (string.Equals(name, "NTFS", StringComparison.OrdinalIgnoreCase)) return PreparationFileSystem.Ntfs;
        if (string.Equals(name, "ReFS", StringComparison.OrdinalIgnoreCase)) return PreparationFileSystem.ReFs;
        if (string.Equals(name, "exFAT", StringComparison.OrdinalIgnoreCase)) return PreparationFileSystem.ExFat;
        if (string.Equals(name, "FAT32", StringComparison.OrdinalIgnoreCase)) return PreparationFileSystem.Fat32;
        return PreparationFileSystem.Unknown;
    }

    internal static long? ClusterBytes((uint Sectors, uint Bytes)? geometry)
    {
        if (geometry is not { } pair) return null;
        ulong product = (ulong)pair.Sectors * pair.Bytes;
        return product is > 0 and <= long.MaxValue ? (long)product : null;
    }
}
