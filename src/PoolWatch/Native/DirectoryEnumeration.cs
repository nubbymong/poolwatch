using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Engine.Storage;

namespace PoolWatch.Native;

internal enum DirectoryInformation { IdContinue = 10, IdRestart = 11, FullContinue = 14, FullRestart = 15 }

internal interface IDirectoryEnumerationNative
{
    string? FixedVolume(string drive);
    SafeFileHandle OpenDirectory(ReadOnlySpan<char> name, SafeFileHandle? parent, uint access, uint share, uint options,
        uint attributes, out int error);
    int ReadAttributes(SafeFileHandle directory, out FileAttributes attributes, out uint reparseTag);
    int ReadDirectory(SafeFileHandle directory, DirectoryInformation info, Span<byte> buffer);
    int ReadExact(SafeFileHandle directory, ReadOnlySpan<char> leaf, bool ids, Span<byte> buffer, out int written);
}

internal sealed partial class DirectoryEnumeration : IDirectoryEnumerationNative
{
    public unsafe string? FixedVolume(string drive)
    {
        char* devices = stackalloc char[512];
        int length = NativeMethods.QueryDosDeviceW(drive, devices, 512);
        if (length is <= 0 or > 512) return null;
        // QueryDosDevice returns the current target first. Accept only a physical volume device, never a SUBST or UNC mapping.
        var names = new ReadOnlySpan<char>(devices, length);
        int end = names.IndexOf('\0');
        if (end <= 0 || !StorageDiscoveryDisk.IsVolumeDevice(names[..end])) return null;
        string volume = new(names[..end]);
        return NativeMethods.GetDriveTypeW(@"\\?\GLOBALROOT" + volume + "\\") == 3 ? volume : null;
    }

    public unsafe SafeFileHandle OpenDirectory(ReadOnlySpan<char> name, SafeFileHandle? parent, uint access,
        uint share, uint options, uint attributes, out int error)
    {
        // FILE_DIRECTORY_FILE is enforced by the open itself. Each lookup after the volume root is one component
        // relative to the previous handle, with OBJ_DONT_REPARSE and FILE_OPEN_REPARSE_POINT.
        fixed (char* buffer = name)
        {
            ushort bytes = checked((ushort)(name.Length * sizeof(char)));
            var unicode = new UnicodeString { Length = bytes, MaximumLength = bytes, Buffer = buffer };
            var obj = new ObjectAttributes
            {
                Length = sizeof(ObjectAttributes),
                RootDirectory = parent?.DangerousGetHandle() ?? IntPtr.Zero,
                ObjectName = &unicode,
                Attributes = attributes
            };
            int status = NtOpenFile(out var handle, access, ref obj, out _, share, options);
            GC.KeepAlive(parent);
            error = status < 0 ? (int)RtlNtStatusToDosError(status) : 0;
            return handle;
        }
    }

    public int ReadAttributes(SafeFileHandle directory, out FileAttributes attributes, out uint reparseTag)
    {
        bool ok = GetFileAttributeTagInfo(directory, 9, out var info, 8);
        int error = ok ? 0 : Marshal.GetLastPInvokeError();
        attributes = (FileAttributes)info.Attributes;
        reparseTag = info.ReparseTag;
        return error;
    }

    public unsafe int ReadDirectory(SafeFileHandle directory, DirectoryInformation info, Span<byte> buffer)
    {
        fixed (byte* pointer = buffer)
            return GetFileInformationByHandleEx(directory, info, pointer, (uint)buffer.Length) ? 0 : Marshal.GetLastPInvokeError();
    }

    public unsafe int ReadExact(SafeFileHandle directory, ReadOnlySpan<char> leaf, bool ids, Span<byte> buffer, out int written)
    {
        fixed (char* name = leaf)
        fixed (byte* output = buffer)
        {
            ushort bytes = checked((ushort)(leaf.Length * sizeof(char)));
            var filter = new UnicodeString { Length = bytes, MaximumLength = bytes, Buffer = name };
            // FileIdBothDirectoryInformation / FileFullDirectoryInformation. A fresh handle captures the literal filter.
            int status = NtQueryDirectoryFile(directory, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var result, output,
                (uint)buffer.Length, ids ? 37 : 2, 1, &filter, 1);
            written = 0;
            if (status < 0) return (int)RtlNtStatusToDosError(status);
            long count = result.Information.ToInt64();
            if (count < 0 || count > buffer.Length) return 13; // ERROR_INVALID_DATA
            written = (int)count;
            return 0;
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct UnicodeString
    {
        public ushort Length, MaximumLength;
        public char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { public IntPtr Status, Information; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTagInfo { public uint Attributes, ReparseTag; }

    [LibraryImport("ntdll.dll")]
    private static partial int NtOpenFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, uint share, uint options);

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryDirectoryFile(SafeFileHandle directory, IntPtr completionEvent, IntPtr apc,
        IntPtr apcContext, out IoStatusBlock status, byte* buffer, uint size, int infoClass, byte singleEntry,
        UnicodeString* filter, byte restart);
    [LibraryImport("ntdll.dll")]
    private static partial uint RtlNtStatusToDosError(int status);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileAttributeTagInfo(SafeFileHandle directory, int infoClass, out AttributeTagInfo info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle directory, DirectoryInformation info,
        byte* buffer, uint size);
}
