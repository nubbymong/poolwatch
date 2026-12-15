using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal sealed partial class Enumerator
{
    // This caps sibling entries considered, including skipped entries and mismatched types.
    internal const int WildcardEntries = 256;

    public PreparationMetadataResult ReadExact(string approvedRoot, string absolutePath, PreparationEntryKind kind,
        BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default) =>
        new Root(native, time, ValidPath(approvedRoot) ? approvedRoot : null).ReadExact(absolutePath, kind, checkpoint, cancellationToken);

    public DirectoryReadResult ReadPattern(string approvedRoot, string absolutePattern, PreparationEntryKind kind, PreparationMatchVisitor visit,
        BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default)
    {
        if (absolutePattern is not { Length: > 3 and <= 32760 } || !ValidPath(approvedRoot))
            return new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);
        int star = absolutePattern.IndexOf('*');
        if (star < 3 || absolutePattern[star - 1] != '\\' ||
            star + 1 < absolutePattern.Length && absolutePattern[star + 1] != '\\' || absolutePattern.LastIndexOf('*') != star)
            return new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);

        string parent = ParentOf(absolutePattern, star - 1);
        if (!ValidPath(absolutePattern.Replace('*', 'x')) || !ValidPath(parent) || !Within(parent, approvedRoot))
            return new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);

        var root = new Root(native, time, approvedRoot);
        string suffix = absolutePattern[(star + 1)..];
        var children = new List<string>();
        DirectoryReadResult? gap = null;
        int scanned = 0;
        bool bounded = false;
        var expanded = root.ReadLimitedDirectory(parent, entry =>
        {
            scanned++;
            // Intermediate matches must be directories.
            if (!KindMatches(entry.IsDirectory, suffix.Length != 0 ? PreparationEntryKind.Directory : kind)) return;
            if (entry.IsReparsePoint || entry.IsOffline)
            {
                gap ??= Skip(entry);
                return;
            }
            if (entry.Name.Length > 255 || entry.Name.Contains('\\'))
            {
                gap ??= new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);
                return;
            }
            string name = entry.Name.ToString();
            string path = ChildOf(parent, name);
            if (!ValidPath(path))
            {
                gap ??= new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);
                return;
            }
            if (suffix.Length == 0) visit(path, entry);
            else children.Add(name);
        }, n =>
        {
            if (checkpoint is not null && !checkpoint(n)) return false;
            bounded = scanned >= WildcardEntries;
            return !bounded;
        }, cancellationToken, WildcardEntries);

        if (expanded.State == DirectoryReadState.Stopped && !bounded) return expanded;
        if (cancellationToken.IsCancellationRequested) return Stopped(expanded.UsedFallback);
        if (expanded.State != DirectoryReadState.Complete)
            gap = bounded ? expanded with { Reason = ReasonCode.MoreData } : expanded;

        bool fallback = expanded.UsedFallback;
        foreach (string child in children)
        {
            string path = ChildOf(parent, child) + suffix;
            var found = root.ReadExact(path, kind, checkpoint, cancellationToken);
            fallback |= found.Read.UsedFallback;
            if (found.Read.State == DirectoryReadState.Stopped) return found.Read with { UsedFallback = fallback };
            if (found.Read.State != DirectoryReadState.Complete && !MissingPath(found.Read))
                gap ??= found.Read;
            if (found.Read.State == DirectoryReadState.Complete && found.Entry is { } entry)
                visit(path, new EntryRef(path.AsSpan(path.LastIndexOf('\\') + 1), entry.Attributes, entry.Length,
                    entry.AllocationSize, entry.LastWriteFileTime, entry.FileId, entry.ReparseTag, entry.HasInvalidSize));
        }

        return (gap ?? new DirectoryReadResult(DirectoryReadState.Complete)) with { UsedFallback = fallback };
    }

    private static string ParentOf(string path, int separator) => path[..(separator == 2 ? 3 : separator)];
    private static string ChildOf(string parent, string leaf) => parent.EndsWith('\\') ? parent + leaf : parent + "\\" + leaf;

    internal static bool MissingPath(DirectoryReadResult read) =>
        read.State == DirectoryReadState.Failed && read.Reason == ReasonCode.Vanished && read.Win32Error is 2 or 3;

    private static bool KindMatches(bool directory, PreparationEntryKind kind) =>
        kind is PreparationEntryKind.Either || kind == (directory ? PreparationEntryKind.Directory : PreparationEntryKind.File);

    private static DirectoryReadResult Skip(EntryRef entry) => entry.IsReparsePoint
        ? new(DirectoryReadState.Skipped, ReasonCode.ReparsePoint, ReparseTag: entry.ReparseTag)
        : new(DirectoryReadState.Skipped, ReasonCode.Offline);

    private sealed partial class Root
    {
        internal PreparationMetadataResult ReadExact(string path, PreparationEntryKind kind, BatchCheckpoint? checkpoint,
            CancellationToken cancellationToken)
        {
            if (approvedRoot is null || !ValidPath(path) || path.Length <= approvedRoot.Length || !Within(path, approvedRoot))
                return new(new(DirectoryReadState.Failed, ReasonCode.InvalidParameter), null);

            int separator = path.LastIndexOf('\\');
            PreparationEntryMetadata? entry = null;
            var read = ReadPinned(ParentOf(path, separator), (SafeFileHandle handle, ref Batch batch, ref bool fallback) =>
                QueryLeaf(handle, path, separator + 1, kind, ref batch, ref fallback, out entry), checkpoint, cancellationToken);
            return new(read, read.State is DirectoryReadState.Complete or DirectoryReadState.Skipped ? entry : null);
        }

        private DirectoryReadResult QueryLeaf(SafeFileHandle directory, string path, int leafStart, PreparationEntryKind kind,
            ref Batch batch, ref bool fallback, out PreparationEntryMetadata? metadata)
        {
            var leaf = path.AsSpan(leafStart);
            // One validated component is at most 255 UTF-16 code units plus the largest header.
            Span<byte> buffer = stackalloc byte[1024];
            metadata = null;
            if (!batch.Check()) return Stopped();
            int error = native.ReadExact(directory, leaf, !fallback, buffer, out int written);
            if (!batch.Check()) return Stopped();
            if (!fallback && Unsupported(error))
            {
                fallback = true;
                Volatile.Write(ref useFallback, 1);
                error = native.ReadExact(directory, leaf, false, buffer, out written);
                if (!batch.Check()) return Stopped();
            }

            if (error is 2 or NoMoreFiles) return new(DirectoryReadState.Complete);
            if (error != 0) return Error(error);
            if (written is <= 0 || written > buffer.Length) return Error(InvalidData);

            PreparationEntryMetadata? found = null;
            DirectoryReadResult outcome = new(DirectoryReadState.Complete);
            int delivered = 0;
            var parsed = Parse(buffer[..written], !fallback, entry =>
            {
                delivered++;
                // A short-name alias returned for an exact expression is a different literal leaf.
                if (!entry.Name.Equals(path.AsSpan(leafStart), StringComparison.OrdinalIgnoreCase))
                {
                    outcome = new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);
                    return;
                }
                if (!KindMatches(entry.IsDirectory, kind)) return;
                found = new(entry.Attributes, entry.Length, entry.AllocationSize, entry.LastWriteFileTime, entry.FileId, entry.ReparseTag, entry.HasInvalidSize);
                if (entry.IsReparsePoint || entry.IsOffline) outcome = Skip(entry);
            }, ref batch);
            if (parsed == ParseResult.Stopped) return Stopped();
            if (parsed != ParseResult.Complete || delivered != 1) return Error(InvalidData);
            metadata = found;
            return outcome;
        }
    }
}
