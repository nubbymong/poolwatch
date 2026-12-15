using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal enum PreparationEntryKind { File, Directory, Either }

internal readonly record struct PreparationEntryMetadata(FileAttributes Attributes, long Length, long AllocationSize,
    long LastWriteFileTime, ulong FileId, uint ReparseTag = 0, bool HasInvalidSize = false)
{
    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
    public bool IsReparsePoint => (Attributes & FileAttributes.ReparsePoint) != 0;
    public bool IsOffline => (Attributes & EntryRef.OfflineOrRecall) != 0;
}

internal readonly record struct PreparationMetadataResult(DirectoryReadResult Read, PreparationEntryMetadata? Entry);

internal delegate void PreparationMatchVisitor(string absolutePath, EntryRef entry);

internal interface IPreparationMetadataSource
{
    PreparationMetadataResult ReadExact(string approvedRoot, string absolutePath, PreparationEntryKind kind,
        BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default);

    DirectoryReadResult ReadPattern(string approvedRoot, string absolutePattern, PreparationEntryKind kind, PreparationMatchVisitor visit,
        BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default);
}
