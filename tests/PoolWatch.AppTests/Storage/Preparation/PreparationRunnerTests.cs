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
        public Action<RootPlan>? AtRoot;
        public Func<RootPlan, Budget, RootResult>? Result;
        public CancellationToken WorkerToken;
        public RootPlan[] Plan = [new("cache", PreparationPhase.Caches, 1, "Cache")];
        public string Revision = "2026-01-01.1";
        public PreparationScope? Pin(CancellationToken stop)
        {
            Interlocked.Increment(ref Requests);
            return new(Revision, new string('a', 64), new string('b', 64),
                Plan);
        }
        public PreparationMachineFacts Drives(CancellationToken stop)
        {
            WorkerToken = stop;
            OnDrives?.Invoke();
            return new([], false);
        }
        public HarnessFact[] Harnesses(Budget budget, CancellationToken stop) => [];
        public RootResult Measure(RootPlan root, PreparationMachineFacts facts, Budget budget, CancellationToken stop)
        {
            WorkerToken = stop;
            Interlocked.Increment(ref Reads);
            OnMeasure?.Invoke();
            AtRoot?.Invoke(root);
            return Result?.Invoke(root, budget) ?? RootResult.Skip(root.Id, RootReason.Absent);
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
    public async Task BusyThenReadyDoesNotImplyMissingReadings()
    {
        var memory = new Memory();
        LivePicture live = LivePicture.Busy;
        using var runner = Create(memory, new Work(), () => live);
        await runner.Initialise();
        await runner.Start();
        Assert.Equal(PreparationPause.Pressure, memory.Run!.Pause);
        live = LivePicture.Ready;
        await runner.Resume();
        Assert.True(memory.Run!.Finished);
        Assert.False(memory.Run.Conservative);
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
    public async Task AnotherSessionWaitsUntilThePreviousDrainIsPublished()
    {
        using var entered = new ManualResetEventSlim();
        using var leave = new ManualResetEventSlim();
        using var nextEntered = new ManualResetEventSlim();
        using var first = Create(new Memory(), new Work
        {
            OnMeasure = () => { entered.Set(); leave.Wait(TimeSpan.FromSeconds(5)); }
        });
        bool? stillDraining = null;
        using var next = Create(new Memory(), new Work
        {
            OnDrives = () => { stillDraining = first.Snapshot.Draining; nextEntered.Set(); }
        });
        await first.Initialise();
        await next.Initialise();
        first.Changed += () =>
        {
            if (first.Snapshot is not { Draining: true, Run.Pause: PreparationPause.User }) return;
            // Hold the pause notification open while the blocked read returns. The runner
            // cannot clear Draining until this callback leaves its state lock.
            leave.Set();
            nextEntered.Wait(TimeSpan.FromMilliseconds(200));
        };
        var running = first.Start();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var waiting = next.Start();
        first.Pause();
        await Task.WhenAll(running, waiting).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(nextEntered.IsSet);
        Assert.False(stillDraining);
        Assert.False(first.Snapshot.Draining);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeadlinePublishesPartialBeforeBlockedWorkersDrain(bool blockDrive)
    {
        var clock = new DeadlineClock();
        using var entered = new ManualResetEventSlim();
        using var leave = new ManualResetEventSlim();
        using var firstSaved = new ManualResetEventSlim();
        using var otherEntered = new ManualResetEventSlim();
        var work = new Work
        {
            Plan = [new("first", PreparationPhase.Caches, 1, "Cache"), new("second", PreparationPhase.Caches, 1, "Cache"),
                new("third", PreparationPhase.Caches, 1, "Cache")]
        };
        void Block() { entered.Set(); leave.Wait(TimeSpan.FromSeconds(10)); }
        if (blockDrive) work.OnDrives = Block;
        else work.AtRoot = root => { if (root.Id == "second") Block(); };
        work.Result = KnownContribution;
        var scope = work.Pin(default)!;
        var saved = PreparationRun.Begin(Guid.NewGuid(), clock.GetUtcNow(), scope.Revision, scope.Digest, scope.Plan) with
        {
            ScopeDigest = scope.ScopeDigest, ActiveMs = Budget.MaxActiveMs - 100, Status = PreparationStatus.Paused,
            Pause = PreparationPause.User, PausedAt = clock.GetUtcNow()
        };
        var memory = new Memory { Run = saved };
        using var runner = new PreparationRunner(memory, work, () => LivePicture.Ready, headroom: () => true, time: clock);
        using var other = Create(new Memory(), new Work { OnDrives = otherEntered.Set });
        runner.Changed += () =>
        {
            if (runner.Snapshot.Run?.Results.Any(root => root.Id == "first" && root.Status == RootStatus.Complete) == true)
                firstSaved.Set();
        };
        await runner.Initialise();
        await other.Initialise();
        var resumed = runner.Resume();
        Task? competing = null;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal(TimeSpan.FromMilliseconds(100), clock.Due);
            if (!blockDrive) Assert.True(firstSaved.Wait(TimeSpan.FromSeconds(2)));
            clock.Expire();
            await resumed.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.False(runner.Snapshot.Working);
            Assert.True(runner.Snapshot.Draining);
            var partial = Assert.IsType<PreparationRun>(runner.Snapshot.Run);
            Assert.True(partial.Finished);
            Assert.True(partial.Partial);
            Assert.Equal(PreparationLimit.Time, partial.Limit);
            Assert.Equal(Budget.MaxActiveMs, partial.ActiveMs);
            Assert.Equal(saved.ActiveMs, partial.Coverage.ActiveMs);
            Assert.True(partial.Valid());
            Assert.True(work.WorkerToken.IsCancellationRequested);
            Assert.Equal(blockDrive ? 0 : 1, partial.Coverage.Interrupted);
            var first = Assert.Single(partial.Results, result => result.Id == "first");
            Assert.Equal(blockDrive ? RootReason.Limit : RootReason.None, first.Reason);
            Assert.Equal(blockDrive ? null : 42L, first.Bytes);
            Assert.Equal(blockDrive ? 0 : 1, partial.Coverage.Entries);
            var second = Assert.Single(partial.Results, result => result.Id == "second");
            Assert.Equal(blockDrive ? RootStatus.Skipped : RootStatus.Interrupted, second.Status);
            Assert.Equal(PreparationLimit.Time, second.Limit);
            Assert.Equal(RootStatus.Skipped, Assert.Single(partial.Results, result => result.Id == "third").Status);
            Assert.Equal(blockDrive, partial.Machine?.VolumeListUnavailable);
            Assert.True(runner.Acknowledge(partial.RunId, false));
            Assert.False(runner.Acknowledge(partial.RunId, false));
            Assert.True(runner.RecordCheck());
            runner.Cancel();
            Assert.Equal(PreparationStatus.Checked, runner.Snapshot.Run?.Status);

            Assert.Same(resumed, runner.Start());
            competing = other.Start();
            Assert.False(otherEntered.Wait(TimeSpan.FromMilliseconds(100)));
        }
        finally
        {
            leave.Set();
            await resumed.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.NotNull(competing);
        await competing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(otherEntered.IsSet);
        Assert.False(runner.Snapshot.Draining);
        Assert.Equal(PreparationStatus.Checked, memory.Run!.Status);
        Assert.Equal(PreparationLimit.Time, memory.Run.Limit);
        Assert.Equal(PreparationLimit.Time, Assert.Single(memory.Run.Results, result => result.Id == "second").Limit);
    }

    [Fact]
    public async Task PauseKeepsCompletedCompanionAndRetriesOnlyTheInterruptedRoot()
    {
        using var entered = new ManualResetEventSlim();
        using var leave = new ManualResetEventSlim();
        using var firstSaved = new ManualResetEventSlim();
        var observed = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var work = new Work
        {
            Plan = [new("first", PreparationPhase.Caches, 1, "Cache"), new("second", PreparationPhase.Caches, 1, "Cache")],
            Result = KnownContribution
        };
        work.AtRoot = root =>
        {
            observed.Enqueue(root.Id);
            if (root.Id == "second") { entered.Set(); leave.Wait(TimeSpan.FromSeconds(10)); }
        };
        var memory = new Memory();
        using var runner = Create(memory, work, () => LivePicture.Ready);
        runner.Changed += () =>
        {
            if (runner.Snapshot.Run?.Results.Any(root => root.Id == "first" && root.Status == RootStatus.Complete) == true)
                firstSaved.Set();
        };
        await runner.Initialise();
        var start = runner.Start();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(firstSaved.Wait(TimeSpan.FromSeconds(5)));
            runner.Pause();
            Assert.True(runner.Snapshot.Draining);
            Assert.Same(start, runner.Resume());
            var paused = memory.Run!;
            Assert.Equal(PreparationStatus.Paused, paused.Status);
            Assert.Equal(1, paused.Coverage.Interrupted);
            Assert.Equal(1, paused.Coverage.Entries);
            Assert.Equal(42, Assert.Single(paused.Results, root => root.Id == "first").Bytes);
        }
        finally { leave.Set(); }
        await start.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(runner.Snapshot.Draining);
        work.AtRoot = root => observed.Enqueue(root.Id);

        await runner.Resume().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, observed.Count(id => id == "first"));
        Assert.Equal(2, observed.Count(id => id == "second"));
        Assert.Equal(PreparationStatus.Measured, memory.Run!.Status);
        Assert.Equal(0, memory.Run.Coverage.Interrupted);
        Assert.Equal(2, memory.Run.Coverage.Entries);
        Assert.All(memory.Run.Results, root => Assert.Equal(42, root.Bytes));
    }

    private static RootResult KnownContribution(RootPlan root, Budget budget) =>
        budget.TryTake(1)
            ? new(root.Id, 'C', RootStatus.Complete, RootReason.None, PreparationLimit.None, 1, 42, null, false, 0, 0, 0, 0)
            : RootResult.Skip(root.Id, RootReason.Limit);
    private sealed class DeadlineClock : TimeProvider
    {
        private long ticks;
        private SimpleTimer? timer;
        public TimeSpan Due { get; private set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            Due = dueTime;
            return timer = new(() => callback(state));
        }

        public void Expire()
        {
            Interlocked.Add(ref ticks, Due.Ticks);
            timer!.Fire();
        }

        private sealed class SimpleTimer(Action fire) : ITimer
        {
            public void Fire() => fire();
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new InvalidOperationException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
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
