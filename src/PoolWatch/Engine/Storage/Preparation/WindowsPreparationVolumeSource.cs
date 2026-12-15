using System.Runtime.InteropServices;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal sealed partial class WindowsPreparationVolumeSource : IPreparationVolumeSource
{
    internal static WindowsPreparationVolumeSource Instance { get; } = new();

    private WindowsPreparationVolumeSource() { }

    public uint? LogicalDriveMask()
    {
        uint mask = GetLogicalDrives();
        return mask == 0 ? null : mask;
    }

    public unsafe string? DriveMapping(char letter)
    {
        if (!char.IsAsciiLetterUpper(letter)) return null;
        const int capacity = 512;
        char* buffer = stackalloc char[capacity];
        uint length = QueryDosDeviceW(letter + ":", buffer, capacity);
        if (length is < 2 or > capacity) return null;
        var written = new ReadOnlySpan<char>(buffer, (int)length);
        int end = written.IndexOf('\0');
        return end > 0 ? new string(written[..end]) : null;
    }

    public PreparationDriveKind GetDriveType(string root) => GetDriveTypeW(root) switch
    {
        1 => PreparationDriveKind.Offline,
        2 => PreparationDriveKind.Removable,
        3 => PreparationDriveKind.Fixed,
        4 => PreparationDriveKind.Network,
        5 => PreparationDriveKind.Optical,
        6 => PreparationDriveKind.RamDisk,
        _ => PreparationDriveKind.Unknown,
    };

    public PreparationVolumeCapacity? ReadCapacity(string root) =>
        GetDiskFreeSpaceExW(root, out ulong available, out ulong total, out ulong free)
            ? new(total, free, available) : null;

    public unsafe (string Name, uint Flags)? ReadFileSystem(string root)
    {
        const int capacity = 261;
        char* fileSystem = stackalloc char[capacity];
        if (!GetVolumeInformationW(root, null, 0, out _, out _, out uint flags, fileSystem, capacity)) return null;
        var written = new ReadOnlySpan<char>(fileSystem, capacity);
        int end = written.IndexOf('\0');
        return end > 0 ? (new string(written[..end]), flags) : null;
    }

    public (uint Sectors, uint Bytes)? ReadClusterGeometry(string root) =>
        GetDiskFreeSpaceW(root, out uint sectors, out uint bytes, out _, out _) ? (sectors, bytes) : null;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetLogicalDrives();

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial uint QueryDosDeviceW(string deviceName, char* target, uint length);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetDriveTypeW(string root);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(string root, out ulong available, out ulong total, out ulong free);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceW(string root, out uint sectors, out uint bytes,
        out uint freeClusters, out uint totalClusters);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumeInformationW(string root, char* label, uint labelLength,
        out uint serial, out uint maxComponent, out uint flags, char* fileSystem, uint fileSystemLength);
}
