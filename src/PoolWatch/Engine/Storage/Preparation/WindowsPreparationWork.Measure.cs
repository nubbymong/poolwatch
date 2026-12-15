using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal sealed partial class WindowsPreparationWork
{
    public RootResult Measure(RootPlan root, PreparationMachineFacts facts, Budget budget, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (Volatile.Read(ref pinned) is not { } state || !state.Roots.TryGetValue(root.Id, out var binding) ||
            root != binding.Plan)
            return RootResult.Skip(root.Id, RootReason.NotApproved);

        var location = binding.Location;
        if (location.Path is not { } path || location.ApprovedBase is null)
            return RootResult.Skip(root.Id, RootReason.NotApproved);
        char drive = Drive(path);
        if (location.DuplicateOf is not null)
            return RootResult.Skip(root.Id, RootReason.Duplicate, drive) with { CrossCategoryOverlap = location.CrossCategoryOverlap };
        if (!budget.TryTake(0)) return RootResult.Skip(root.Id, RootReason.Limit, drive) with { Limit = budget.StopReason };
        if (state.Devices.GetValueOrDefault(drive) is null) return RootResult.Skip(root.Id, RootReason.Unsafe, drive);
        if (!CurrentDevice(state, drive) || !string.Equals(state.Policy.Resolve(location.Rule), path, StringComparison.Ordinal))
            return RootResult.Skip(root.Id, RootReason.Changed, drive);

        var volume = facts.Volumes.FirstOrDefault(item => item.DriveLetter == drive);
        if (volume is null) return RootResult.Skip(root.Id, RootReason.Unavailable, drive);
        if (volume.DriveKind != PreparationDriveKind.Fixed) return RootResult.Skip(root.Id, RootReason.Unsafe, drive);
        if (location.Rule.Purpose != PreparationPurpose.Repository && volume.Sizing == PreparationVolumeSizing.NotMeasured)
            return RootResult.Skip(root.Id, RootReason.Unsupported, drive);

        if (location.Rule.Purpose == PreparationPurpose.DiskImage)
            return MeasureImages(state.Metadata, root.Id, volume, location, budget, stop);
        if (path.Contains('*'))
            return MeasureWildcard(state, root, volume, location, budget, stop);
        if (location.WildcardExclusion && location.Nested.Contains(path, StringComparer.OrdinalIgnoreCase))
            return RootResult.Skip(root.Id, RootReason.Limit, drive) with { Limit = PreparationLimit.Wildcards };

        var measured = state.Sizer.Measure(root, path, volume, location.Nested, state.Catalogue.Preparation!.SkipNames, budget, stop);
        return location.WildcardExclusion && measured.Status == RootStatus.Complete
            ? measured with { Status = RootStatus.Partial, Reason = RootReason.Limit, Limit = PreparationLimit.Wildcards }
            : measured;
    }

    private static RootResult MeasureImages(IPreparationMetadataSource source, string id, PreparationVolumeFact volume,
        PreparedLocation location, Budget budget, CancellationToken stop)
    {
        string path = location.Path!;
        var total = new Measurement(id, volume.DriveLetter, budget);
        var ids = new HashSet<ulong>();
        DirectoryReadResult read;
        if (path.Contains('*'))
        {
            read = source.ReadPattern(location.ApprovedBase!, path, PreparationEntryKind.File,
                (_, entry) => Add(entry.Attributes, entry.Length, entry.AllocationSize, entry.FileId, entry.HasInvalidSize),
                total.Checkpoint, stop);
        }
        else
        {
            var found = source.ReadExact(location.ApprovedBase!, path, PreparationEntryKind.File, total.Checkpoint, stop);
            read = found.Read;
            if (found.Entry is { } entry)
                Add(entry.Attributes, entry.Length, entry.AllocationSize, entry.FileId, entry.HasInvalidSize);
        }

        stop.ThrowIfCancellationRequested();
        total.Record(read);
        return total.Result();

        void Add(FileAttributes attributes, long length, long allocation, ulong fileId, bool invalid)
        {
            if ((attributes & FileAttributes.ReparsePoint) != 0) { total.Links++; return; }
            if ((attributes & EntryRef.OfflineOrRecall) != 0) { total.Offline++; return; }
            if ((attributes & FileAttributes.Directory) != 0) { total.Note(RootReason.Unsafe); return; }
            if (fileId != 0 && !ids.Add(fileId)) return;
            if (invalid || FileSystemSizes.Observed(volume, length, allocation) is not { } size)
            {
                total.Note(RootReason.InvalidLength);
                return;
            }
            total.AddBytes(size);
        }
    }

    private static RootResult MeasureWildcard(Pinned state, RootPlan root, PreparationVolumeFact volume,
        PreparedLocation location, Budget budget, CancellationToken stop)
    {
        var total = new Measurement(root.Id, volume.DriveLetter, budget);
        var children = new List<string>();
        var expanded = state.Metadata.ReadPattern(location.ApprovedBase!, location.Path!, PreparationEntryKind.Directory,
            (child, _) => children.Add(child), total.Checkpoint, stop);
        stop.ThrowIfCancellationRequested();
        bool boundedExpansion = expanded is { State: DirectoryReadState.Stopped, Reason: ReasonCode.MoreData };
        total.Record(expanded);
        if ((expanded.State != DirectoryReadState.Stopped || boundedExpansion) && !budget.Stopped)
        {
            children.Sort(StringComparer.Ordinal);
            foreach (string child in children)
            {
                if (!budget.TryTake(0)) break;
                if (location.Nested.Contains(child, StringComparer.OrdinalIgnoreCase)) continue;
                var measured = state.Sizer.Measure(root, child, volume, location.Nested, state.Catalogue.Preparation!.SkipNames, budget, stop);
                total.Record(measured);
            }
        }
        return total.Result();
    }

    private sealed class Measurement(string id, char drive, Budget budget)
    {
        private readonly long started = budget.ElapsedMs;
        private readonly List<PreparationChildSize> leaders = [];
        private long bytes, entries;
        private bool observed, fallback;
        private int native;
        private RootReason reason;
        private PreparationLimit limit;
        internal int Links, Offline;

        internal bool Checkpoint(int count)
        {
            if (!budget.TryTake(count)) return false;
            entries += count;
            return true;
        }

        internal void AddBytes(long size)
        {
            if (size > long.MaxValue - bytes)
            {
                Note(RootReason.InvalidLength);
                return;
            }
            bytes += size;
            observed = true;
        }

        internal void Record(RootResult part)
        {
            if (part.Bytes is { } size) AddBytes(size);
            entries += part.Entries;
            Links += part.SkippedLinks;
            Offline += part.OfflineEntries;
            fallback |= part.UsedFallback;
            if (limit == PreparationLimit.None) limit = part.Limit;
            if (part.Reason != RootReason.Absent) Note(part.Reason, part.NativeError);
            leaders.AddRange(part.LargestSeen);
        }

        internal void Record(DirectoryReadResult read)
        {
            fallback |= read.UsedFallback;
            if (read.State == DirectoryReadState.Complete || Enumerator.MissingPath(read)) return;
            if (read is { State: DirectoryReadState.Stopped, Reason: ReasonCode.MoreData })
            {
                limit = PreparationLimit.Wildcards;
                Note(RootReason.Limit);
                return;
            }
            if (read.State == DirectoryReadState.Stopped)
            {
                Note(RootReason.Limit);
                return;
            }
            if (read.Reason == ReasonCode.ReparsePoint) Links = Math.Max(Links, 1);
            if (read.Reason == ReasonCode.Offline) Offline = Math.Max(Offline, 1);
            Note(read.Reason switch
            {
                ReasonCode.Denied => RootReason.Denied,
                ReasonCode.Locked => RootReason.Unreadable,
                ReasonCode.Vanished => RootReason.Moved,
                ReasonCode.InvalidParameter or ReasonCode.Network => RootReason.Unsafe,
                ReasonCode.DeviceError => RootReason.Unavailable,
                ReasonCode.ReparsePoint => RootReason.Reparse,
                ReasonCode.Offline => RootReason.Offline,
                _ => RootReason.Failed
            }, read.Win32Error);
        }

        internal void Note(RootReason why, int code = 0)
        {
            if (reason != RootReason.None || why == RootReason.None) return;
            reason = why;
            native = code;
        }

        internal RootResult Result()
        {
            if (budget.Stopped)
            {
                limit = budget.StopReason;
                Note(RootReason.Limit);
            }
            if (!observed && reason == RootReason.None) reason = RootReason.Absent;
            var status = !observed ? RootStatus.Skipped : reason == RootReason.None ? RootStatus.Complete : RootStatus.Partial;
            return new(id, drive, status, reason, limit, entries, observed ? bytes : null, null, fallback, Links, Offline, native,
                Math.Max(0, budget.ElapsedMs - started))
            {
                LargestSeen = observed ? leaders.OrderByDescending(item => item.Bytes).ThenByDescending(item => item.Entries)
                    .Take(Budget.MaxLeaders).ToArray() : []
            };
        }
    }

    public IReadOnlyList<PreparationHarnessDisplay> HarnessDisplay(PreparationRun run)
    {
        var section = Volatile.Read(ref pinned)?.Catalogue.Preparation;
        if (section?.Digest != run.Digest || section?.Revision != run.Revision) section = null;
        return run.Harnesses.Select(fact =>
        {
            var approved = section?.Harnesses.FirstOrDefault(harness => harness.Id == fact.Id);
            return new PreparationHarnessDisplay(fact.Id, approved?.DisplayName ?? DisplayName(fact.Id) ?? "",
                approved?.TemporaryBehaviour ?? DefaultTemporaryBehaviour(fact.Id), fact.Evidence);
        }).Where(row => row.DisplayName.Length > 0).ToArray();
    }

    private static string? DefaultTemporaryBehaviour(string id) => id == "codex"
        ? "Codex keeps temporary helper files in its default local tmp folder."
        : null;

    private static string? DisplayName(string id) => id switch
    {
        "claude-code" => "Claude Code",
        "codex" => "Codex",
        "cursor" => "Cursor",
        "vscode" => "VS Code",
        "windsurf" => "Windsurf",
        "gemini-cli" => "Gemini CLI",
        "opencode" => "OpenCode",
        "aider" => "Aider",
        "copilot" => "GitHub Copilot",
        "ollama" => "Ollama",
        "lmstudio" => "LM Studio",
        "docker" => "Docker Desktop",
        "wsl" => "WSL",
        "jetbrains" => "JetBrains IDEs",
        _ => null
    };
}
