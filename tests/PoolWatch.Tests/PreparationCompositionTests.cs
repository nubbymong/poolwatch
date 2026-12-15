using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Tests;

public sealed class PreparationCompositionTests
{
    [Fact]
    public void Shows_observed_categories_but_adds_no_remainder_or_duplicate()
    {
        var run = Fixture(new(100, 70, 70), Result("cache.1", 10), Result("temp.1", 5),
            RootResult.Skip("cache.2", RootReason.Duplicate, 'D'));

        var summary = Composition.Of(run);
        var drive = Assert.Single(summary.Drives);
        Assert.Equal(new PreparationVolumeCapacity(100, 70, 70), drive.Capacity);
        Assert.Equal(["cache", "temp"], drive.Segments.Select(category => category.Purpose));
        Assert.Equal([10UL, 5], drive.Segments.Select(category => category.Bytes));
        Assert.True(drive.Categories[0].SharedStore);
        Assert.False(summary.Partial);
    }

    [Fact]
    public void Keeps_category_evidence_when_observed_lengths_exceed_capacity()
    {
        var drive = Assert.Single(Composition.Of(Fixture(new(100, 50, 50), Result("cache.1", 90), Result("temp.1", 80))).Drives);

        Assert.True(drive.ExceedsCapacity);
        Assert.Empty(drive.Segments);
        Assert.Equal([90UL, 80], drive.Categories.Select(category => category.Bytes!.Value));
    }

    [Fact]
    public void Quota_totals_do_not_support_a_capacity_comparison()
    {
        var drive = Assert.Single(Composition.Of(Fixture(new(10, 80, 5), Result("cache.1", 90))).Drives);

        Assert.False(drive.ExceedsCapacity);
        Assert.Empty(drive.Segments);
        Assert.Equal(90UL, Assert.Single(drive.Categories).Bytes);
    }

    [Fact]
    public void A_stack_never_goes_past_capacity_when_free_space_is_added()
    {
        var drive = Assert.Single(Composition.Of(Fixture(new(100, 80, 80), Result("cache.1", 40))).Drives);

        Assert.False(drive.ExceedsCapacity);
        Assert.Empty(drive.Segments);
        Assert.Equal(40UL, Assert.Single(drive.Categories).Bytes);
    }

    [Fact]
    public void Checkpoint_rejects_shortlist_rows_outside_the_root_contribution()
    {
        var root = Result("cache.1", 10) with { LargestSeen = [new(3, 2), new(7, 1)] };
        Assert.True(Fixture(new(100, 70, 70), root).Valid());
        Assert.False(Fixture(new(100, 70, 70), root with { LargestSeen = [new(6, 2), new(6, 1)] }).Valid());
        Assert.False(Fixture(new(100, 70, 70), root with { LargestSeen = new PreparationChildSize[6] }).Valid());
        Assert.False(Fixture(new(100, 70, 70), root with { LargestSeen = [new(-1, 0)] }).Valid());
    }

    private static RootResult Result(string id, long bytes) =>
        new(id, 'D', RootStatus.Complete, RootReason.None, PreparationLimit.None, 4, bytes, null, false, 0, 0, 0, 1);

    private static PreparationRun Fixture(PreparationVolumeCapacity capacity, params RootResult[] results)
    {
        RootPlan[] plan =
        [
            new("cache.1", PreparationPhase.Caches, 1, "cache") { SharedStore = true },
            new("cache.2", PreparationPhase.Caches, 1, "cache"),
            new("temp.1", PreparationPhase.Temporary, 1, "temp"),
        ];
        var volume = new PreparationVolumeFact('D', PreparationDriveKind.Fixed, PreparationFileSystem.Ntfs,
            PreparationVolumeSizing.LogicalLength, PreparationVolumeReason.None, capacity, null, null, null, false, null);
        return PreparationRun.Begin(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "fixture", new string('a', 64), plan) with
        {
            Results = results, Machine = new([volume], false), Entries = results.Sum(root => root.Entries),
        };
    }
}
