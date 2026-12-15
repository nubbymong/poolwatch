using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal delegate void EntryVisitor(EntryRef entry);
internal delegate bool BatchCheckpoint(int entries);

internal interface IDirectorySource
{
    /// <summary>Creates a session for an already approved local path. No system calls occur here.</summary>
    IDirectoryRoot OpenRoot(string approvedRoot);
}

internal interface IDirectoryRoot
{
    /// <summary>
    /// Streams metadata from one directory at or below the root. A checkpoint receives the number of delivered entries
    /// since the last checkpoint and can stop the read. There may be checkpoints with zero entries. The entry's name
    /// span is valid for the visitor call only. A stopped read can have delivered some entries.
    /// </summary>
    DirectoryReadResult ReadDirectory(string directory, EntryVisitor visit, BatchCheckpoint? checkpoint = null,
        CancellationToken cancellationToken = default);
}
