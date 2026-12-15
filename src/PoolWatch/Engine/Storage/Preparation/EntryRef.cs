namespace PoolWatch.Engine.Storage.Preparation;

internal readonly ref struct EntryRef
{
    internal const FileAttributes OfflineOrRecall = FileAttributes.Offline | (FileAttributes)(0x00040000 | 0x00400000);
    private const long MaxFileTime = 2_650_467_743_999_999_999;

    public ReadOnlySpan<char> Name { get; }
    public FileAttributes Attributes { get; }
    public long Length { get; }
    public long AllocationSize { get; }
    public long LastWriteFileTime { get; }
    public ulong FileId { get; }
    public uint ReparseTag { get; }

    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    public bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;
    public bool IsOffline => (Attributes & OfflineOrRecall) != 0;
    public bool HasInvalidSize { get; }

    public EntryRef(ReadOnlySpan<char> name, FileAttributes attributes, long length, long allocationSize,
        long lastWriteFileTime, ulong fileId, uint reparseTag = 0, bool hasInvalidSize = false)
    {
        Name = name;
        Attributes = attributes;
        HasInvalidSize = !IsOffline && (hasInvalidSize || length < 0 || allocationSize < 0);
        Length = IsOffline ? 0 : Math.Max(length, 0);
        AllocationSize = IsOffline ? 0 : Math.Max(allocationSize, 0);
        LastWriteFileTime = lastWriteFileTime is > 0 and <= MaxFileTime ? lastWriteFileTime : 0;
        FileId = fileId;
        ReparseTag = reparseTag;
    }
}
