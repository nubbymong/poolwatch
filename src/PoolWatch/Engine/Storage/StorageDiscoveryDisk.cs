using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage;

/// <summary>Fixed drive metadata and handle-relative reads for the exact file names the catalogue selects.</summary>
internal static class StorageDiscoveryDisk
{
    private const uint DriveFixed = 3;
    private const uint FileReadData = 0x0001, FileTraverse = 0x0020;
    private const uint FileDirectoryFile = 0x0001, FileNonDirectoryFile = 0x0040, FileSynchronousIoNonalert = 0x0020;
    private const uint ObjCaseInsensitive = 0x00000040, ObjDontReparse = 0x00001000;
    private const string VolumeDevicePrefix = @"\Device\HarddiskVolume";

    public static IEnumerable<DriveFact> FixedDrives(StorageDiscoveryBudget budget)
    {
        budget.Check();
        foreach (string root in Environment.GetLogicalDrives())
        {
            budget.Check();
            if (root.Length != 3 || !char.IsAsciiLetterUpper(root[0])) continue;
            string drive = root[..2];
            if (FixedDevice(drive, budget, DriveMapping, NativeMethods.GetDriveTypeW) is not { } device) continue;
            using var handle = Open(device + "\\", null, folder: true, read: false, budget);
            budget.Check();
            if (handle is null || !VolumeInfo(handle, drive, out var info))
            {
                budget.Incomplete();
                yield return new(drive, "", "Unknown");
                continue;
            }
            yield return info;
        }
    }

    public static StorageDiscoveryFile? FileAt(string candidate, StorageDiscoveryBudget budget, int maxBytes, bool noWait = false) =>
        FileAt(candidate, budget, maxBytes, DriveMapping, NativeMethods.GetDriveTypeW, noWait);

    internal static StorageDiscoveryFile? FileAt(string candidate, StorageDiscoveryBudget budget, int maxBytes,
        Func<string, string?> driveMapping, Func<string, uint> driveType, bool noWait = false)
    {
        budget.Check();
        if (!StorageDiscoveryPath.Full(candidate, out string path) || path.Length <= 3 ||
            FixedDevice(path[..2], budget, driveMapping, driveType) is not { } device)
        {
            budget.Incomplete();
            return null;
        }

        SafeFileHandle? current = Open(device + "\\", null, folder: true, read: false, budget);
        try
        {
            string[] parts = path[3..].Split('\\');
            for (int index = 0; current is not null && index < parts.Length; index++)
            {
                bool folder = index < parts.Length - 1;
                var next = Open(parts[index], current, folder, !folder && maxBytes > 0, budget, noWait && !folder);
                current.Dispose();
                current = next;
            }
            if (current is null) return null;
            budget.Check();
            if (!GetFileInformationByHandle(current, out var info))
            {
                budget.Incomplete();
                return null;
            }
            long length = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
            if (length <= 0)
            {
                if (maxBytes > 0) budget.Incomplete();
                return null;
            }
            DateOnly? created = CreatedDate(info);
            if (maxBytes <= 0) return new(created);
            if (length > maxBytes || info.NumberOfLinks != 1)
            {
                budget.Incomplete();
                return null;
            }

            byte[] contents = new byte[(int)length];
            int read = 0;
            while (read < contents.Length)
            {
                budget.Check();
                int actual = RandomAccess.Read(current, contents.AsSpan(read), read);
                if (actual == 0)
                {
                    budget.Incomplete();
                    return null;
                }
                read += actual;
            }
            return new(created, contents);
        }
        catch (Exception ex) when (StorageDiscoveryBudget.ReadFailure(ex))
        {
            budget.Incomplete();
            return null;
        }
        finally { current?.Dispose(); }
    }

    private static string? FixedDevice(string drive, StorageDiscoveryBudget budget, Func<string, string?> driveMapping,
        Func<string, uint> driveType)
    {
        budget.Check();
        if (driveMapping(drive) is not { } device || !IsVolumeDevice(device)) return null;

        // Resolve the drive letter in the DOS map only once. All subsequent opens use the checked local volume,
        // including if the drive letter is repointed after this read.
        budget.Check();
        return driveType(@"\\?\GLOBALROOT" + device + "\\") == DriveFixed ? device : null;
    }

    private static unsafe string? DriveMapping(string drive)
    {
        char* mapping = stackalloc char[512];
        int length = NativeMethods.QueryDosDeviceW(drive, mapping, 512);
        if (length <= 0 || length > 512) return null;
        var names = new ReadOnlySpan<char>(mapping, length);
        int end = names.IndexOf('\0');
        return end > 0 ? new(names[..end]) : null;
    }

    internal static bool IsVolumeDevice(ReadOnlySpan<char> name)
    {
        if (!name.StartsWith(VolumeDevicePrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = name[VolumeDevicePrefix.Length..];
        if (suffix.Length is < 1 or > 8) return false;
        foreach (char digit in suffix)
            if (!char.IsAsciiDigit(digit)) return false;
        return true;
    }

    private static unsafe SafeFileHandle? Open(string name, SafeFileHandle? parent, bool folder, bool read, StorageDiscoveryBudget budget,
        bool noWait = false)
    {
        budget.Check();
        uint access = NoFollow.SYNCHRONIZE | NoFollow.FILE_READ_ATTRIBUTES | (folder ? FileTraverse : read ? FileReadData : 0);
        uint mode = FileSynchronousIoNonalert | NoFollow.FILE_FLAG_OPEN_REPARSE_POINT | (folder ? FileDirectoryFile : FileNonDirectoryFile);
        if (noWait) mode |= NoWaitOpen.GiveUpRatherThanWait;
        uint share = read ? NoFollow.FILE_SHARE_READ : NoFollow.ShareAll;
        fixed (char* p = name)
        {
            ushort length = checked((ushort)(name.Length * sizeof(char)));
            var ntName = new UnicodeString { Length = length, MaximumLength = length, Buffer = (IntPtr)p };
            var attributes = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                ObjectName = (IntPtr)(&ntName),
                RootDirectory = parent?.DangerousGetHandle() ?? IntPtr.Zero,
                Attributes = ObjCaseInsensitive | ObjDontReparse
            };
            int status = NtOpenFile(out var handle, access, ref attributes, out _, share, mode);
            GC.KeepAlive(parent);
            bool use = false;
            try
            {
                budget.Check();
                if (status >= 0 && status != NoWaitOpen.StatusGivenUp && !handle.IsInvalid && LinkNative.OnDisk(handle))
                {
                    budget.Check();
                    use = GetFileInformationByHandle(handle, out var info) &&
                        ((FileAttributes)info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;
                    if (use) return handle;
                }
                int error = status < 0 ? RtlNtStatusToDosError(status) : 0;
                if (error is not (NoFollow.ERROR_FILE_NOT_FOUND or NoFollow.ERROR_PATH_NOT_FOUND))
                    budget.Incomplete();
                return null;
            }
            finally { if (!use) handle.Dispose(); }
        }
    }

    private static unsafe bool VolumeInfo(SafeFileHandle drive, string letter, out DriveFact info)
    {
        char* label = stackalloc char[261];
        char* fileSystem = stackalloc char[261];
        info = new(letter, "", "Unknown");
        if (!GetVolumeInformationByHandleW(drive, label, 261, out _, out _, out _, fileSystem, 261)) return false;
        var labelChars = new ReadOnlySpan<char>(label, 261);
        var fsChars = new ReadOnlySpan<char>(fileSystem, 261);
        int endOfLabel = labelChars.IndexOf('\0');
        int endOfFs = fsChars.IndexOf('\0');
        if (endOfLabel < 0 || endOfFs < 0) return false;
        info = new(letter, new string(labelChars[..endOfLabel]), new string(fsChars[..endOfFs]));
        return true;
    }

    private static DateOnly? CreatedDate(ByHandleFileInformation info)
    {
        long fileTime = ((long)info.CreationHigh << 32) | info.CreationLow;
        if (fileTime <= 0) return null;
        try { return DateOnly.FromDateTime(DateTime.FromFileTimeUtc(fileTime)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory, ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { public IntPtr Status, Information; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint Attributes, CreationLow, CreationHigh, LastAccessLow, LastAccessHigh, LastWriteLow, LastWriteHigh,
            VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtOpenFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, uint share, uint options);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetVolumeInformationByHandleW(SafeFileHandle file, char* name, uint nameSize,
        out uint serial, out uint maxComponent, out uint flags, char* fileSystem, uint fileSystemSize);
}
