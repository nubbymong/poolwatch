using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.AppTests;

[Collection("Preparation worker")]
public sealed class PreparationRunnerTests
{
    private sealed class Memory : IPreparationStore
    {
        public PreparationRun? Run;
        public bool Refuse;
        public SavedPreparation Load() => Run is null ? new(PreparationLoad.Pending) : new(PreparationLoad.Saved, Run);
        public bool Save(PreparationRun run, bool replaceCorrupt = false)
        {
            if (Refuse || !run.Valid()) return false;
            Run = run;
            return true;
        }
    }

    private sealed class Work : IPreparationWork
    {
        public int Requests, Reads;
        public Action? OnMeasure;
        public Action? OnDrives;
        public string Revision = "2026-01-01.1";
        public PreparationScope? Pin(CancellationToken stop)
        {
            Interlocked.Increment(ref Requests);
            return new(Revision, new string('a', 64), new string('b', 64),
                [new("cache", PreparationPhase.Caches, 1, "Cache")]);
        }
        public PreparationMachineFacts Drives(CancellationToken stop)
        {
            OnDrives?.Invoke();
            return new([], false);
        }
        public HarnessFact[] Harnesses(Budget budget, CancellationToken stop) => [];
        public RootResult Measure(RootPlan root, PreparationMachineFacts facts, Budget budget, CancellationToken stop)
        {
            Interlocked.Increment(ref Reads);
            OnMeasure?.Invoke();
            return RootResult.Skip(root.Id, RootReason.Absent);
        }
    }

    private static PreparationRunner Create(Memory memory, Work work, Func<LivePicture>? live = null) =>
        new(memory, work, live ?? (() => LivePicture.Conservative), headroom: () => true);

    [Fact]
    public async Task OnlyStartConsentsAndTwoRequestsJoinTheSameRun()
    {
        var memory = new Memory();
        var work = new Work();
        using var gate = new ManualResetEventSlim();
        work.OnMeasure = () => gate.Wait(TimeSpan.FromSeconds(5));
        using var runner = Create(memory, work);
        await runner.Initialise();
        Assert.Equal(0, work.Requests);
        var started = runner.Start();
        Assert.Same(started, runner.Start());
        gate.Set();
        await started;
        Assert.Equal(1, work.Reads);
        Assert.True(memory.Run!.Finished);
        Assert.True(memory.Run.Conservative);
        Assert.Single(memory.Run.Results);
        Assert.Equal(PreparationStatus.Measured, runner.Snapshot.Run!.Status);
        Assert.True(runner.Acknowledge(memory.Run.RunId, false));
        Assert.False(runner.Acknowledge(memory.Run.RunId, false));
        Assert.True(runner.RecordCheck());
        Assert.Equal(PreparationStatus.Checked, memory.Run.Status);
        Assert.False(runner.Acknowledge(memory.Run.RunId, false));
    }

    [Fact]
    public async Task PauseWinsAcrossRestartAndCancelWithdrawsPermission()
    {
        var memory = new Memory();
        var work = new Work();
        using (var runner = Create(memory, work))
        {
            await runner.Initialise();
            work.OnMeasure = runner.Pause;
            await runner.Start();
            Assert.Equal(PreparationPause.User, memory.Run!.Pause);
            Assert.False(runner.Acknowledge(memory.Run.RunId, true));
            Assert.False(runner.Acknowledge(memory.Run.RunId, false));
        }
        using var next = Create(memory, work);
        await next.Initialise();
        Assert.Equal(1, work.Reads);
        work.OnMeasure = next.Cancel;
        await next.Resume();
        Assert.Equal(PreparationStatus.Cancelled, memory.Run!.Status);
        using var last = Create(memory, work);
        await last.Initialise();
        Assert.Equal(2, work.Reads);
    }

    [Fact]
    public async Task PressurePausesAndAChangedPackCannotGrantMoreWork()
    {
        var memory = new Memory();
        var work = new Work();
        LivePicture live = LivePicture.Busy;
        using var runner = Create(memory, work, () => live);
        await runner.Initialise();
        await runner.Start();
        Assert.Equal(PreparationPause.Pressure, memory.Run!.Pause);
        Assert.Equal(0, work.Reads);
        live = LivePicture.Ready;
        work.Revision = "2026-01-02.1";
        await runner.Resume();
        Assert.Equal(PreparationProblem.Changed, runner.Snapshot.Problem);
        Assert.Equal(0, work.Reads);
    }

    [Fact]
    public async Task PauseIsDurableEvenWhileAWindowsCallIsBlocked()
    {
        var memory = new Memory();
        using var entered = new ManualResetEventSlim();
        using var leave = new ManualResetEventSlim();
        var work = new Work { OnDrives = () => { entered.Set(); leave.Wait(TimeSpan.FromSeconds(10)); } };
        using var runner = Create(memory, work);
        await runner.Initialise();
        var task = runner.Start();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(memory.Run!.ReservedMs > 0);
            runner.Pause();
            Assert.Equal(PreparationPause.User, memory.Run.Pause);
            runner.Sleep();
            Assert.Equal(PreparationPause.User, memory.Run.Pause);
        }
        finally { leave.Set(); }
        await task;
        Assert.Equal(PreparationPause.User, memory.Run!.Pause);
        Assert.Equal(0, memory.Run.Coverage.Entries);
        Assert.Equal(0, work.Reads);
    }

    [Fact]
    public async Task FailedCheckpointPreventsAnyMeasurement()
    {
        var memory = new Memory { Refuse = true };
        var work = new Work();
        using var runner = Create(memory, work);
        await runner.Initialise();
        await runner.Start();
        Assert.Equal(PreparationProblem.Save, runner.Snapshot.Problem);
        Assert.Equal(0, work.Reads);
    }
}
