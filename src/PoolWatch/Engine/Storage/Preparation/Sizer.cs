using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

/// <summary>Measures one approved root. All paths and directory names stay inside the walk.</summary>
internal sealed class Sizer(IDirectorySource source)
{
    public RootResult Measure(RootPlan plan, string approvedPath, PreparationVolumeFact volume,
        IReadOnlyList<string> nestedRoots, IReadOnlyList<string> skipNames, Budget budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (volume.DriveKind != PreparationDriveKind.Fixed || approvedPath.Length < 3 ||
            approvedPath[1] != ':' || approvedPath[2] != '\\' ||
            char.ToUpperInvariant(approvedPath[0]) != volume.DriveLetter)
            return RootResult.Skip(plan.Id, RootReason.Unsafe, volume.DriveLetter);
        bool markers = plan.Phase == PreparationPhase.Markers;
        if (plan.Depth is < 0 or > Budget.MaxDepth || (!markers &&
            (volume.Sizing == PreparationVolumeSizing.NotMeasured ||
             volume.Sizing == PreparationVolumeSizing.AllocationEstimate && volume.ClusterBytes is not > 0)))
            return RootResult.Skip(plan.Id, RootReason.Unsupported, volume.DriveLetter);

        string root = TrimRoot(approvedPath);
        var exclusions = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string supplied in nestedRoots)
        {
            string nested = TrimRoot(supplied);
            if (string.Equals(root, nested, StringComparison.OrdinalIgnoreCase))
                return RootResult.Skip(plan.Id, RootReason.Duplicate, volume.DriveLetter);
            if (!nested.StartsWith(root, StringComparison.OrdinalIgnoreCase) || nested.Length <= root.Length ||
                (!root.EndsWith('\\') && nested[root.Length] != '\\')) continue;
            int separator = nested.LastIndexOf('\\');
            string parent = nested[..Math.Max(3, separator)];
            if (!exclusions.TryGetValue(parent, out var names)) exclusions.Add(parent, names = []);
            names.Add(nested[(separator + 1)..]);
        }

        int depth = markers || plan.Bounded ? plan.Depth : Math.Min(plan.Depth, 1);
        var walk = new Walk(source.OpenRoot(root), volume, markers, depth, exclusions, skipNames, budget, token);
        return walk.Run(plan, root);
    }

    private static string TrimRoot(string path) => path.Length > 3 ? path.TrimEnd('\\') : path;

    // The path is retained only while this directory is queued or ranked. Names of files stay in EntryRef spans.
    internal sealed class Node(string path, int reservedBytes = 0)
    {
        public string Path { get; } = path;
        public int ReservedBytes { get; } = reservedBytes;
        public List<Node>? Children;
        public long DirectBytes, DirectEntries;
        public bool Marked, Observed;
        public PreparationLimit Omitted;
    }

    private sealed class Walk(IDirectoryRoot directory, PreparationVolumeFact volume, bool markers, int depth,
        Dictionary<string, List<string>> exclusions, IReadOnlyList<string> skipNames, Budget budget, CancellationToken token)
    {
        private readonly HashSet<Node> _pending = [];
        private long _entries, _bytes;
        private int _markers, _links, _offline, _nativeError;
        private bool _fallback, _observed;
        private RootReason _reason;
        private PreparationLimit _limit;

        public RootResult Run(RootPlan plan, string root)
        {
            long started = budget.ElapsedMs;
            PreparationChildSize[] leaders = [];
            try
            {
                var top = new Node(root);
                if (markers) Descend(top, 0);
                else leaders = Size(top, plan.Bounded);
                token.ThrowIfCancellationRequested();

                var limit = budget.StopReason == PreparationLimit.None ? _limit : budget.StopReason;
                var reason = _reason == RootReason.None && limit != PreparationLimit.None ? RootReason.Limit : _reason;
                var status = !_observed ? RootStatus.Skipped : reason == RootReason.None ? RootStatus.Complete : RootStatus.Partial;
                return new(plan.Id, volume.DriveLetter, status, reason, limit, _entries,
                    _observed && !markers ? _bytes : null, _observed && markers ? _markers : null,
                    _fallback, _links, _offline, _nativeError, Math.Max(0, budget.ElapsedMs - started))
                {
                    LargestSeen = leaders,
                };
            }
            finally
            {
                foreach (var node in _pending) budget.ReleasePath(node.ReservedBytes);
            }
        }

        private PreparationChildSize[] Size(Node top, bool bounded)
        {
            Read(top, 0);
            if (top.Children is not { } children) return [];
            int read = 0;
            while (read < children.Count && CheckWork())
            {
                var child = children[read++];
                Read(child, 1);
                if (!child.Observed) Release(child);
            }

            // The remainder was never read. It cannot appear among the largest seen children.
            for (int index = read; index < children.Count; index++) Release(children[index]);
            children.RemoveRange(read, children.Count - read);
            children.RemoveAll(child => !child.Observed);
            TopChildren.Order(children);
            int count = Math.Min(children.Count, Budget.MaxLeaders);
            var leaders = new PreparationChildSize[count];
            for (int index = 0; index < children.Count; index++)
            {
                var child = children[index];
                if (index >= count)
                {
                    if (bounded && child.Children is { Count: > 0 }) NoteLimit(PreparationLimit.Children);
                    if (child.Children is { } omitted)
                        foreach (var node in omitted) Release(node);
                }
                else
                {
                    long beforeBytes = _bytes, beforeEntries = _entries;
                    if (bounded && child.Children is { } descendants) DescendChildren(descendants, 2);
                    leaders[index] = new(child.DirectBytes + (_bytes - beforeBytes),
                        child.DirectEntries + (_entries - beforeEntries));
                }
                child.Children = null;
            }
            foreach (var child in children) Release(child);
            children.Clear();
            return leaders;
        }

        private void Descend(Node node, int level)
        {
            if (!CheckWork()) return;
            Read(node, level);
            if (node.Children is { } children)
            {
                if (node.Marked)
                {
                    foreach (var child in children) Release(child);
                    children.Clear();
                }
                else DescendChildren(children, level + 1);
            }
            Release(node);
        }

        private void DescendChildren(List<Node> children, int level)
        {
            children.Reverse();
            while (children.Count > 0 && CheckWork())
            {
                var child = children[^1];
                children.RemoveAt(children.Count - 1);
                Descend(child, level);
            }
        }

        private void Read(Node node, int level)
        {
            if (!CheckWork()) return;
            exclusions.TryGetValue(node.Path, out var excluded);
            long beforeBytes = _bytes, beforeEntries = _entries;
            var result = directory.ReadDirectory(node.Path, Visit,
                _ => CheckWork() && !node.Marked, token);
            CheckWork();
            _fallback |= result.UsedFallback;
            node.DirectBytes = _bytes - beforeBytes;
            node.DirectEntries = _entries - beforeEntries;
            node.Observed = result.State == DirectoryReadState.Complete || node.DirectEntries > 0;
            _observed |= node.Observed;
            if (!node.Marked) NoteLimit(node.Omitted);
            if (result.State != DirectoryReadState.Complete && !node.Marked &&
                !(result.State == DirectoryReadState.Stopped && budget.Stopped))
            {
                var reason = Reason(result, level);
                if (_reason == RootReason.None) (_reason, _nativeError) = (reason, result.Win32Error);
            }

            void Visit(EntryRef entry)
            {
                if (token.IsCancellationRequested || !budget.TryTakeEntry()) return;
                _entries++;
                _observed = true;
                if (node.Marked || HasName(excluded, entry.Name)) return;
                if (entry.IsReparsePoint) { _links++; return; }
                if (entry.IsOffline) { _offline++; return; }
                if (MarkerCounter.IsMarker(entry.Name))
                {
                    if (markers) { node.Marked = true; _markers++; }
                    return;
                }
                // A marker is counted above but must never reach the directory queue.
                if (HasName(skipNames, entry.Name)) return;
                if (entry.IsDirectory) Queue(node, level, entry.Name);
                else if (!markers) AddFile(entry);
            }
        }

        private void Queue(Node parent, int level, ReadOnlySpan<char> name)
        {
            if (level >= depth) { parent.Omitted = PreparationLimit.Depth; return; }
            if (parent.Omitted != PreparationLimit.None) return;
            if (name.IsEmpty || name.SequenceEqual(".") || name.SequenceEqual("..") || name.IndexOfAny('\\', '/', ':') >= 0 || name.Contains('\0'))
            {
                if (_reason == RootReason.None) _reason = RootReason.Unsafe;
                return;
            }
            if (parent.Children?.Count == Budget.MaxChildren) { parent.Omitted = PreparationLimit.Children; return; }
            ReadOnlySpan<char> separator = parent.Path.EndsWith('\\') ? "" : "\\";
            long chars = (long)parent.Path.Length + separator.Length + name.Length;
            if (chars > 32_767) { parent.Omitted = PreparationLimit.PathBytes; return; }
            int bytes = (int)chars * sizeof(char);
            var limit = budget.ReservePath(bytes);
            if (limit != PreparationLimit.None) { parent.Omitted = limit; return; }

            var node = new Node(string.Concat(parent.Path.AsSpan(), separator, name), bytes);
            _pending.Add(node);
            (parent.Children ??= []).Add(node);
        }

        private void AddFile(EntryRef entry)
        {
            if (!entry.HasInvalidSize && FileSystemSizes.Observed(volume, entry.Length, entry.AllocationSize) is { } size &&
                size <= long.MaxValue - _bytes)
                _bytes += size;
            else if (_reason == RootReason.None) _reason = RootReason.InvalidLength;
        }

        private void NoteLimit(PreparationLimit limit)
        {
            if (_limit == PreparationLimit.None) _limit = limit;
        }

        private void Release(Node node)
        {
            if (_pending.Remove(node)) budget.ReleasePath(node.ReservedBytes);
        }

        private bool CheckWork()
        {
            token.ThrowIfCancellationRequested();
            return budget.TryTake(0);
        }

        private static bool HasName(IReadOnlyList<string>? choices, ReadOnlySpan<char> name)
        {
            if (choices is null) return false;
            for (int index = 0; index < choices.Count; index++)
                if (name.Equals(choices[index], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static RootReason Reason(DirectoryReadResult read, int level) => read.Reason switch
        {
            ReasonCode.Denied => RootReason.Denied,
            ReasonCode.Vanished when level == 0 && Enumerator.MissingPath(read) => RootReason.Absent,
            ReasonCode.Vanished => RootReason.Changed,
            ReasonCode.Network or ReasonCode.InvalidParameter => RootReason.Unsafe,
            ReasonCode.Offline => RootReason.Offline,
            ReasonCode.ReparsePoint => RootReason.Reparse,
            _ => RootReason.Unreadable,
        };
    }
}
