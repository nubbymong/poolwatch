using PoolWatch.Engine.Storage.Preparation;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.AppTests;

public class PreparationBudgetTests
{
    [Fact]
    public void FiveMillionStopsAtTwoMillionAndSharesTheLimit()
    {
        var budget = new Budget();
        Parallel.For(0, 2, _ =>
        {
            for (int i = 0; i < 2_500_000; i += 32)
                if (!budget.TryTake(32)) break;
        });
        Assert.Equal(2_000_000, budget.Entries);
        Assert.Equal(PreparationLimit.Entries, budget.StopReason);
        Assert.False(budget.TryTake(1));
    }

    [Fact]
    public void RestartUsesOnlyRemainingTimeAndEntries()
    {
        long clock = 0;
        var budget = new Budget(1_999_998, 59_990, () => clock);
        Assert.True(budget.TryTake(1));
        clock = 10;
        Assert.False(budget.TryTake(1));
        Assert.Equal(PreparationLimit.Time, budget.StopReason);
        Assert.Equal(60_000, budget.ElapsedMs);
        Assert.Equal(1_999_999, budget.Entries);
        Assert.Throws<ArgumentOutOfRangeException>(() => new Budget(-1));
    }

    [Fact]
    public void QueueAndPathLimitsAreSharedAndReleased()
    {
        var budget = new Budget();
        Assert.Equal(PreparationLimit.None, budget.ReservePath(8 * 1024 * 1024));
        Assert.Equal(PreparationLimit.PathBytes, budget.ReservePath(1));
        budget.ReleasePath(8 * 1024 * 1024);
        for (int i = 0; i < 100_000; i++) Assert.Equal(PreparationLimit.None, budget.ReservePath(1));
        Assert.Equal(PreparationLimit.Queue, budget.ReservePath(1));
        budget.ReleasePath(1);
        Assert.Equal(PreparationLimit.None, budget.ReservePath(1));
        Assert.False(budget.Stopped);
    }

    [Fact]
    public void MemoryAndCancellationStopBeforeNextBatch()
    {
        bool room = true;
        var budget = new Budget(headroom: () => room);
        Assert.True(budget.TryTake(256));
        room = false;
        Assert.False(budget.TryTake(0));
        Assert.Equal(PreparationLimit.Memory, budget.StopReason);
        using var cancel = new CancellationTokenSource();
        budget = new Budget(token: cancel.Token);
        cancel.Cancel();
        Assert.False(budget.TryTake(0));
        Assert.Equal(PreparationLimit.Interrupted, budget.StopReason);
    }
}
