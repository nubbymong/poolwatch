using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.AppTests.Storage.Preparation;

public sealed class SizerTests
{
    private const string Root = @"D:\fixture";
    private static readonly RootPlan Direct = new("cache.1", PreparationPhase.Caches, 1, "cache");
    private static readonly PreparationVolumeFact Ntfs = new('D', PreparationDriveKind.Fixed, PreparationFileSystem.Ntfs,
        PreparationVolumeSizing.LogicalLength, PreparationVolumeReason.None, null, null, null, null, false, null);

    [Fact]
    public void Direct_observes_root_and_immediate_children_with_explicit_depth_limit()
    {
        var source = new Fixture();
        source.At(Root, Dir("child"), File("root-file", 3));
        source.At(Root + @"\child", Dir("deep"), File("child-file", 7));
        source.At(Root + @"\child\deep", File("deep-file", 2));

        var result = Measure(source);

        Assert.Equal(10, result.Bytes);
        Assert.Equal(4, result.Entries);
        Assert.Equal(RootStatus.Partial, result.Status);
        Assert.Equal(PreparationLimit.Depth, result.Limit);
        Assert.Equal([new PreparationChildSize(7, 2)], result.LargestSeen);
        Assert.Equal([Root, Root + @"\child"], source.Reads);
    }

    [Fact]
    public void Bounded_selects_five_by_direct_bytes_then_entries_then_ordinal_name()
    {
        var source = new Fixture();
        source.At(Root, Dir("d"), Dir("c"), Dir("b"), Dir("a"), Dir("more-entries"), Dir("more-bytes"), Dir("Z"));
        foreach (var name in new[] { "d", "c", "b", "a", "Z" })
        {
            source.At(Root + "\\" + name, File("file", 1), Dir("deep"));
            source.At(Root + "\\" + name + @"\deep", File("file", name[0]));
        }
        source.At(Root + @"\more-entries", File("file", 1), File("empty", 0), Dir("deep"));
        source.At(Root + @"\more-entries\deep", File("file", 3));
        source.At(Root + @"\more-bytes", File("file", 9), Dir("deep"));
        source.At(Root + @"\more-bytes\deep", File("file", 5));

        var result = Measure(source, Direct with { Depth = 6, Bounded = true });

        Assert.Equal(PreparationLimit.Children, result.Limit);
        Assert.Equal([14L, 4, 91, 98, 99], result.LargestSeen.Select(size => size.Bytes));
        Assert.DoesNotContain(Root + @"\c\deep", source.Reads);
        Assert.DoesNotContain(Root + @"\d\deep", source.Reads);
    }

    [Fact]
    public void Excludes_nested_directory_nested_file_and_named_subtree_before_attribution()
    {
        var source = new Fixture();
        source.At(Root, Dir("child"), Dir("nested"), Dir("excluded"), File("named.disk", 900));
        source.At(Root + @"\child", File("file", 5));

        var result = Measure(source, nested: [Root + @"\nested", Root + @"\named.disk"], skip: ["excluded"]);
        Assert.Equal(5, result.Bytes);
        Assert.Equal(RootStatus.Complete, result.Status);
        Assert.Equal([Root, Root + @"\child"], source.Reads);
        Assert.Equal(RootReason.Duplicate, Measure(source, nested: [Root]).Reason);
    }

    [Fact]
    public void Hardlinks_count_by_name_and_offline_or_reparse_entries_never_open()
    {
        var source = new Fixture();
        source.At(Root, File("one", 13) with { Id = 1 }, File("two", 13) with { Id = 1 },
            File("offline", 100) with { Attributes = FileAttributes.Offline },
            Dir("junction") with { Attributes = FileAttributes.Directory | FileAttributes.ReparsePoint });

        var result = Measure(source, Direct with { SharedStore = true });

        Assert.Equal(26, result.Bytes);
        Assert.Equal(1, result.OfflineEntries);
        Assert.Equal(1, result.SkippedLinks);
        Assert.Equal([Root], source.Reads);
    }

    [Theory]
    [InlineData(PreparationFileSystem.ExFat)]
    [InlineData(PreparationFileSystem.Fat32)]
    public void Fat_observes_allocation_or_rounds_once_to_the_cluster(PreparationFileSystem fs)
    {
        var source = new Fixture();
        source.At(Root, File("allocated", 1900) with { Allocation = 8192 }, File("rounded", 4097),
            File("empty", 0), File("overflow", long.MaxValue));
        var result = Measure(source, volume: Ntfs with
        {
            FileSystem = fs, Sizing = PreparationVolumeSizing.AllocationEstimate, ClusterBytes = 4096,
        });

        Assert.Equal(16384, result.Bytes);
        Assert.Equal(RootStatus.Partial, result.Status);
        Assert.Equal(RootReason.InvalidLength, result.Reason);
    }

    [Fact]
    public void Markers_count_once_and_no_marker_or_identified_project_subtree_is_opened()
    {
        var source = new Fixture();
        source.At(Root, Dir("repo"), Dir("worktree"), Dir("nested"));
        source.At(Root + @"\repo", Dir("child"), Dir(".git"));
        source.At(Root + @"\worktree", File(".git", 99), File(".git", 1));
        source.At(Root + @"\nested", Dir(".git"));

        var plan = Direct with { Phase = PreparationPhase.Markers, Depth = 6, Bounded = true };
        var outer = Measure(source, plan, nested: [Root + @"\nested"], skip: [".git", "node_modules"]);
        var nested = new Sizer(source).Measure(plan with { Id = "markers.2" }, Root + @"\nested", Ntfs, [], [], new Budget(), default);

        Assert.Equal(2, outer.Markers);
        Assert.Equal(1, nested.Markers);
        Assert.Null(outer.Bytes);
        Assert.Empty(outer.LargestSeen);
        Assert.Equal([Root, Root + @"\repo", Root + @"\worktree", Root + @"\nested"], source.Reads);
    }

    [Fact]
    public void Sizing_unreadable_root_reports_no_measured_value()
    {
        var source = new Fixture { Failure = new(DirectoryReadState.Failed, ReasonCode.Denied, 5) };
        var result = Measure(source);

        Assert.Equal(RootStatus.Skipped, result.Status);
        Assert.Equal(RootReason.Denied, result.Reason);
        Assert.Equal(5, result.NativeError);
        Assert.Null(result.Bytes);
    }

    [Theory]
    [InlineData(2, RootReason.Absent)]
    [InlineData(3, RootReason.Absent)]
    [InlineData(15, RootReason.Changed)]
    [InlineData(1168, RootReason.Changed)]
    [InlineData(1617, RootReason.Changed)]
    public void Top_level_vanished_root_is_absent_only_for_missing_path_errors(int error, RootReason expected)
    {
        var source = new Fixture { Failure = new(DirectoryReadState.Failed, ReasonCode.Vanished, error) };
        var result = Measure(source);
        Assert.Equal(RootStatus.Skipped, result.Status);
        Assert.Equal(expected, result.Reason);
        Assert.Equal(error, result.NativeError);
        Assert.Null(result.Bytes);
    }

    [Fact]
    public void Invalid_native_lengths_do_not_disguise_unreadable_entries_as_empty_files()
    {
        var source = new Fixture();
        source.At(Root, File("good", 4), File("bad-length", -1), File("bad-allocation", 100) with { Allocation = -1 });

        var result = Measure(source);

        Assert.Equal(4, result.Bytes);
        Assert.Equal(RootStatus.Partial, result.Status);
        Assert.Equal(RootReason.InvalidLength, result.Reason);
        Assert.Equal(3, result.Entries);
    }

    [Fact]
    public void Entry_limit_charges_only_admitted_entries_and_releases_path_reservations()
    {
        var source = new Fixture();
        source.At(Root, Dir("first"), File("one", 11), File("late", 400));
        var budget = new Budget(entries: Budget.MaxEntries - 2);

        var result = Measure(source, budget: budget);

        Assert.Equal(11, result.Bytes);
        Assert.Equal(2, result.Entries);
        Assert.Equal(PreparationLimit.Entries, result.Limit);
        Assert.Equal(Budget.MaxEntries, budget.Entries);
        Assert.Equal(PreparationLimit.None, budget.ReservePath(Budget.MaxPathBytes));
        budget.ReleasePath(Budget.MaxPathBytes);
    }

    [Fact]
    public void Cancellation_discards_the_in_flight_root()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new Fixture { AfterRead = cancellation.Cancel };
        source.At(Root, File("one", 10));

        Assert.Throws<OperationCanceledException>(() => new Sizer(source).Measure(Direct, Root, Ntfs, [], [],
            new Budget(), cancellation.Token));
    }

    [Fact]
    public void A_million_file_entries_fit_the_budget_without_per_file_allocations_or_live_checks()
    {
        const int entries = 1_000_000;
        var source = new Fixture { Generate = entries };
        int headroomChecks = 0;
        var budget = new Budget(headroom: () => { headroomChecks++; return true; });
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = Measure(source, budget: budget);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(RootStatus.Complete, result.Status);
        Assert.Equal(entries, result.Entries);
        Assert.Equal(entries * 3L, result.Bytes);
        Assert.InRange(allocated, 0, 128_000);
        Assert.InRange(headroomChecks, 1, entries / Budget.BatchEntries + 10);
    }

    private static RootResult Measure(Fixture source, RootPlan? plan = null, PreparationVolumeFact? volume = null,
        IReadOnlyList<string>? nested = null, IReadOnlyList<string>? skip = null, Budget? budget = null) =>
        new Sizer(source).Measure(plan ?? Direct, Root, volume ?? Ntfs, nested ?? [], skip ?? [], budget ?? new Budget(), default);

    private static Item Dir(string name) => new(name, FileAttributes.Directory, 0);
    private static Item File(string name, long length) => new(name, FileAttributes.Normal, length);
    private sealed record Item(string Name, FileAttributes Attributes, long Length, long Allocation = 0, ulong Id = 0);

    private sealed class Fixture : IDirectorySource, IDirectoryRoot
    {
        private readonly Dictionary<string, Item[]> _tree = new(StringComparer.Ordinal);
        public List<string> Reads { get; } = [];
        public int Generate { get; init; }
        public DirectoryReadResult? Failure { get; init; }
        public Action? AfterRead { get; init; }

        public void At(string path, params Item[] entries) => _tree.Add(path, entries);
        public IDirectoryRoot OpenRoot(string approvedRoot) => this;

        public DirectoryReadResult ReadDirectory(string directory, EntryVisitor visit, BatchCheckpoint? checkpoint = null,
            CancellationToken cancellationToken = default)
        {
            Reads.Add(directory);
            if (checkpoint?.Invoke(0) == false) return new(DirectoryReadState.Stopped);
            if (Failure is { } failure) return failure;
            if (Generate > 0)
            {
                int batch = 0;
                for (int index = 0; index < Generate; index++)
                {
                    visit(new("same-fixture-name", FileAttributes.Normal, 3, 0, 0, 0));
                    if (++batch != Budget.BatchEntries) continue;
                    if (checkpoint?.Invoke(batch) == false) return new(DirectoryReadState.Stopped);
                    batch = 0;
                }
                if (checkpoint?.Invoke(batch) == false) return new(DirectoryReadState.Stopped);
            }
            else
            {
                Assert.True(_tree.TryGetValue(directory, out var entries), $"Unexpected fixture read of {directory}");
                foreach (var entry in entries)
                    visit(new(entry.Name, entry.Attributes, entry.Length, entry.Allocation, 0, entry.Id));
                if (checkpoint?.Invoke(entries.Length) == false) return new(DirectoryReadState.Stopped);
            }
            AfterRead?.Invoke();
            return new(DirectoryReadState.Complete);
        }
    }
}
