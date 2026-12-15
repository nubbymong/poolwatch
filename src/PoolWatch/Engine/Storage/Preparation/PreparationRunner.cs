using System.Runtime.ExceptionServices;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal enum LivePicture { Conservative, Ready, Busy }
internal enum PreparationProblem { None, Loading, Unavailable, Corrupt, Knowledge, Changed, Save, Read }
internal sealed record PreparationSnapshot(PreparationRun? Run, PreparationProblem Problem, bool Working, bool Draining = false);
internal sealed record PreparationScope(string Revision, string Digest, string ScopeDigest, RootPlan[] Plan);

/// <summary>Per-run capabilities. A future host can drive the same commands without owning a window.</summary>
internal interface IPreparationWork
{
    PreparationScope? Pin(CancellationToken stop);
    PreparationMachineFacts Drives(CancellationToken stop);
    HarnessFact[] Harnesses(Budget budget, CancellationToken stop);
    RootResult Measure(RootPlan root, PreparationMachineFacts facts, Budget budget, CancellationToken stop);
}

internal interface IPreparationSession
{
    PreparationSnapshot Snapshot { get; }
    event Action? Changed;
    Task Start();
    Task Resume();
    void Pause();
    void Cancel();
    void Defer();
    bool RecordCheck() => false;
}

/// <summary>The tray owns one session. Opening a view never starts or restarts measurements.</summary>
internal sealed class PreparationRunner(IPreparationStore store, IPreparationWork work, Func<LivePicture> live,
    Func<bool>? headroom = null, TimeProvider? time = null) : IPreparationSession, IDisposable
{
    private static readonly SemaphoreSlim ProcessSlot = new(1, 1);
    private readonly Lock _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private Task _current = Task.CompletedTask;
    private Task _operation = Task.CompletedTask;
    private volatile PreparationSnapshot _snapshot = new(null, PreparationProblem.Loading, false);
    private CancellationTokenSource? _stop;
    private volatile PreparationPause _pause;
    private volatile bool _cancel;
    private bool _disposed;
    public PreparationSnapshot Snapshot => _snapshot;
    public event Action? Changed;

    public Task Initialise() => Launch(initialise: true, start: false);
    public Task Start() => Launch(initialise: false, start: true);
    public Task Resume() => Launch(initialise: false, start: false);
    public void Pause() => Interrupt(PreparationPause.User);
    public void Sleep() => Interrupt(PreparationPause.Sleep);
    public void Cancel() => Interrupt(PreparationPause.None);

    public bool RecordCheck()
    {
        lock (_gate)
        {
            return !_disposed && ReportAvailable && _snapshot.Problem == PreparationProblem.None &&
                _snapshot.Run is { Finished: true } run && (run.Status == PreparationStatus.Checked ||
                    Commit(run with { Status = PreparationStatus.Checked, Phase = PreparationPhase.Consistency }, working: false,
                        allowStopped: _snapshot.Draining, draining: _snapshot.Draining));
        }
    }

    private bool ReportAvailable => _current.IsCompleted ||
        _snapshot is { Working: false, Draining: true, Run: { Finished: true } };

    public bool Acknowledge(Guid id, bool reportOpen)
    {
        lock (_gate)
        {
            if (_disposed || !ReportAvailable || _snapshot.Problem != PreparationProblem.None ||
                _snapshot.Run is not { } run || run.RunId != id) return false;
            var next = run switch
            {
                { Status: PreparationStatus.Paused, Pause: PreparationPause.User or PreparationPause.Pressure,
                    NotifiedPause: false } => run with { NotifiedPause = true },
                { Finished: true, NotifiedComplete: false } => run with { NotifiedComplete = true },
                _ => null
            };
            return next is not null && Commit(next, working: false,
                allowStopped: _snapshot.Draining, draining: _snapshot.Draining) && !reportOpen;
        }
    }

    public void Defer()
    {
        lock (_gate)
        {
            if (_disposed || _snapshot.Working || _snapshot.Problem != PreparationProblem.None || _snapshot.Run is not null) return;
            var deferred = PreparationRun.Begin(Guid.NewGuid(), _time.GetUtcNow(), "deferred", new string('0', 64), []);
            Commit(deferred with { Status = PreparationStatus.Deferred }, working: false);
        }
    }

    private void Interrupt(PreparationPause reason)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (reason == PreparationPause.None) _cancel = true;
            else if (_pause != PreparationPause.User) _pause = reason;
            _stop?.Cancel();
            // Persist the decision before waiting for native reads. A delayed worker cannot
            // publish over this checkpoint, even if Windows shuts down while it is blocked.
            if (_snapshot.Run is { } run && (run.Status == PreparationStatus.Running ||
                run.Status == PreparationStatus.Paused && (_cancel || reason == PreparationPause.User)))
                EndInterrupted(run.Recover());
        }
    }

    private Task Launch(bool initialise, bool start)
    {
        lock (_gate)
        {
            if (_disposed || !_current.IsCompleted) return _operation;
            var before = _snapshot;
            if (initialise && before.Problem != PreparationProblem.Loading) return _current;
            if (!initialise && before.Problem is PreparationProblem.Loading or PreparationProblem.Unavailable) return _current;
            if (!initialise && !start && before.Run?.Status != PreparationStatus.Paused) return _current;
            _pause = PreparationPause.None;
            _cancel = false;
            _stop?.Dispose();
            _stop = new();
            var token = _stop.Token;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _operation = completion.Task;
            _current = drained.Task;
            Publish(before with { Working = true });
            new Thread(() =>
            {
                bool held = false;
                try
                {
                    ProcessSlot.Wait(token);
                    held = true;
                    Execute(before, initialise, start, token, completion);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception)
                {
                    lock (_gate)
                        if (!token.IsCancellationRequested) Publish(new(_snapshot.Run, PreparationProblem.Read, false));
                }
                finally
                {
                    // A timeout can complete the caller's task before the last read returns.
                    // Finish publishing that run's state before admitting another session.
                    try
                    {
                        lock (_gate)
                        {
                            if (_snapshot.Run is { Status: PreparationStatus.Running } run && token.IsCancellationRequested &&
                                _snapshot.Problem != PreparationProblem.Save) EndInterrupted(run.Recover());
                            drained.TrySetResult();
                            if (_snapshot.Working || _snapshot.Draining)
                                Publish(_snapshot with { Working = false, Draining = false });
                            completion.TrySetResult();
                        }
                    }
                    finally { if (held) ProcessSlot.Release(); }
                }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Local Preparation" }.Start();
            return _operation;
        }
    }

    private void Execute(PreparationSnapshot before, bool initialise, bool start, CancellationToken token,
        TaskCompletionSource completion)
    {
        if (initialise)
        {
            var saved = store.Load();
            var state = saved.State switch
            {
                PreparationLoad.Corrupt => PreparationProblem.Corrupt,
                PreparationLoad.Unavailable => PreparationProblem.Unavailable,
                _ => PreparationProblem.None
            };
            before = new(saved.Run, state, true);
            Publish(before);
            if (state != PreparationProblem.None || saved.Run is not
                ({ Status: PreparationStatus.Running } or { Pause: PreparationPause.Exiting or PreparationPause.Sleep or PreparationPause.Pressure }))
                return;
        }
        token.ThrowIfCancellationRequested();
        var scope = work.Pin(token);
        if (scope is null)
        {
            lock (_gate)
                if (!token.IsCancellationRequested) Publish(new(before.Run, PreparationProblem.Knowledge, false));
            return;
        }
        var now = _time.GetUtcNow();
        var run = start
            ? PreparationRun.Begin(Guid.NewGuid(), now, scope.Revision, scope.Digest, scope.Plan) with { ScopeDigest = scope.ScopeDigest }
            : before.Run!.Recover();
        if (run.Digest != scope.Digest || run.Revision != scope.Revision || run.ScopeDigest != scope.ScopeDigest ||
            !run.Plan.SequenceEqual(scope.Plan))
        {
            lock (_gate)
                if (!token.IsCancellationRequested) Publish(new(run, PreparationProblem.Changed, false));
            return;
        }
        long paused = run.PausedAt is { } then ? Math.Max(0, (long)(now - then).TotalMilliseconds) : 0;
        LivePicture picture = live();
        run = run with
        {
            Status = PreparationStatus.Running, Pause = PreparationPause.None,
            PausedMs = checked(run.PausedMs + paused), PausedAt = null,
            Conservative = run.Conservative || picture == LivePicture.Conservative
        };
        if (!Commit(run, replace: start)) return;
        if (picture == LivePicture.Busy) { WaitForPressure(run); return; }
        long initial = Environment.WorkingSet;
        long heap = GC.GetTotalMemory(false);
        long lastMemoryCheck = Environment.TickCount64;
        bool space = true, saveFailed = false, pressure = false;
        var renew = new Lock();
        Budget? allowance = null;
        long observedEntries = run.Entries - run.UnobservedEntries;
        long unobservedTimeBeforeStart = run.UnobservedMs;
        long observedThrough = run.ActiveMs;
        long factsStartedAt = 0;

        void Capture(Budget active, bool observeTime = false)
        {
            long entries = active.Entries, ms = active.ElapsedMs;
            if (observeTime) observedThrough = ms;
            run = run with
            {
                Entries = entries, ActiveMs = ms, UnobservedEntries = entries - observedEntries,
                UnobservedMs = unobservedTimeBeforeStart + ms - observedThrough
            };
        }
        bool Room()
        {
            lock (renew)
            {
                if (saveFailed || !space || pressure) return false;
                long tick = Environment.TickCount64;
                if (tick - lastMemoryCheck >= Budget.BatchMs)
                {
                    lastMemoryCheck = tick;
                    space = headroom?.Invoke() ?? (Environment.WorkingSet - initial < Budget.MaxMemory &&
                        GC.GetTotalMemory(false) - heap < Budget.MaxMemory);
                    pressure = live() == LivePicture.Busy;
                    if (!space || pressure) return false;
                }
                // Checkpoints reserve the next block before dispatch. A crash can lose unused
                // allowance, but must never let a resumed scan spend it twice.
                if ((!run.ObservingFacts && run.InFlight.Length == 0) || allowance is null) return true;
                long entries = allowance.Entries, ms = allowance.ElapsedMs;
                if ((entries + 2 * Budget.BatchEntries < run.Entries + run.ReservedEntries ||
                     run.Entries + run.ReservedEntries == Budget.MaxEntries) &&
                    (ms + Budget.BatchMs < run.ActiveMs + run.ReservedMs ||
                     run.ActiveMs + run.ReservedMs == Budget.MaxActiveMs)) return true;
                Capture(allowance);
                run = run with
                {
                    ReservedEntries = Math.Min(65_536, Budget.MaxEntries - run.Entries),
                    ReservedMs = Math.Min(2_000, Budget.MaxActiveMs - run.ActiveMs)
                };
                saveFailed = !Commit(run);
                return !saveFailed;
            }
        }
        long started = _time.GetTimestamp();
        var budget = allowance = new Budget(run.Entries, run.ActiveMs,
            clock: () => (long)_time.GetElapsedTime(started).TotalMilliseconds, headroom: Room, token: token);
        using var deadline = _time.CreateTimer(_ => Expire(token, budget, completion), null,
            TimeSpan.FromMilliseconds(Budget.MaxActiveMs - budget.ElapsedMs), Timeout.InfiniteTimeSpan);
        bool BeginFacts()
        {
            factsStartedAt = budget.Entries;
            run = run with
            {
                ObservingFacts = true, ReservedEntries = Math.Min(65_536, Budget.MaxEntries - run.Entries),
                ReservedMs = Math.Min(2_000, Budget.MaxActiveMs - run.ActiveMs)
            };
            return Commit(run);
        }
        void EndFacts()
        {
            observedEntries += budget.Entries - factsStartedAt;
            Capture(budget, observeTime: true);
            run = run with { ObservingFacts = false, ReservedEntries = 0, ReservedMs = 0 };
        }
        if (run.Machine is null && budget.TryTake(0))
        {
            if (!BeginFacts()) return;
            var machine = work.Drives(token);
            if (budget.TryTake(0))
            {
                EndFacts();
                run = run with { Machine = machine, Phase = PreparationPhase.Harnesses, ActiveMs = budget.ElapsedMs };
                if (!Commit(run)) return;
            }
        }
        if (run.Phase == PreparationPhase.Harnesses && budget.TryTake(0))
        {
            if (!BeginFacts()) return;
            var tools = work.Harnesses(budget, token);
            if (saveFailed) return;
            if (budget.TryTake(0))
            {
                EndFacts();
                run = run with { Harnesses = tools, Entries = budget.Entries, ActiveMs = budget.ElapsedMs,
                    Phase = PreparationPhase.Temporary };
                if (!Commit(run)) return;
            }
        }
        var done = run.Results.Where(r => r.Status != RootStatus.Interrupted).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var phase in run.Plan.Where(p => !done.Contains(p.Id)).GroupBy(p => p.Phase))
        {
            var pending = new Queue<RootPlan>(phase);
            while (pending.Count > 0 && budget.TryTake(0))
            {
                picture = live();
                if (picture == LivePicture.Busy) { WaitForPressure(run); return; }
                RootPlan[] wave = picture == LivePicture.Ready && pending.Count > 1
                    ? [pending.Dequeue(), pending.Dequeue()] : [pending.Dequeue()];
                string[] claimed = wave.Select(p => p.Id).ToArray();
                run = run with
                {
                    Phase = phase.Key, InFlight = claimed,
                    Results = run.Results.Where(result => !claimed.Contains(result.Id, StringComparer.Ordinal)).ToArray(),
                    Conservative = run.Conservative || picture != LivePicture.Ready,
                    ReservedEntries = Math.Min(65_536, Budget.MaxEntries - run.Entries),
                    ReservedMs = Math.Min(2_000, Budget.MaxActiveMs - run.ActiveMs)
                };
                if (!Commit(run)) return;
                long waveEntries = budget.Entries, priorObserved = observedEntries;
                MeasureWave(wave, run.Machine!, budget, token, CommitRoot);
                if (saveFailed || token.IsCancellationRequested) return;
                if (!budget.TryTake(0)) break;

                void CommitRoot(RootPlan plan, RootResult result)
                {
                    lock (renew)
                    {
                        if (saveFailed || token.IsCancellationRequested || budget.Stopped || budget.ElapsedMs >= Budget.MaxActiveMs)
                            return;
                        long available = budget.Entries - waveEntries - (observedEntries - priorObserved);
                        if (result.Id != plan.Id || result.Entries < 0 || result.Entries > available)
                            result = RootResult.Skip(plan.Id, RootReason.Failed);
                        observedEntries += result.Entries;
                        Capture(budget, observeTime: true);
                        run = run with { InFlight = run.InFlight.Where(id => id != plan.Id).ToArray(),
                            Results = [.. run.Results, result] };
                        run = run with
                        {
                            ReservedEntries = run.InFlight.Length == 0 ? 0 : Math.Min(65_536, Budget.MaxEntries - run.Entries),
                            ReservedMs = run.InFlight.Length == 0 ? 0 : Math.Min(2_000, Budget.MaxActiveMs - run.ActiveMs)
                        };
                        saveFailed = !Commit(run);
                    }
                }
            }
            if (budget.Stopped) break;
        }
        token.ThrowIfCancellationRequested();
        if (saveFailed) return;
        if (budget.ElapsedMs >= Budget.MaxActiveMs) budget.TryTake(0);
        Capture(budget, observeTime: !budget.Stopped);
        if (budget.Stopped)
        {
            // The workers returned, so the remaining reservation can be dropped. Their reported
            // but uncommitted observations remain charged outside measured coverage.
            run = (run with { ReservedEntries = 0, ReservedMs = 0 }).Recover(
                pressure ? PreparationLimit.Interrupted : budget.StopReason);
            if (pressure) { WaitForPressure(run); return; }
            run = MarkLimit(run, budget.StopReason);
        }
        run = run with { Phase = PreparationPhase.Compose };
        if (!Commit(run) || token.IsCancellationRequested) return;
        Commit(Finish(run), working: false);
    }

    private void Expire(CancellationToken token, Budget budget, TaskCompletionSource completion)
    {
        lock (_gate)
        {
            if (_disposed || token.IsCancellationRequested || _stop is not { } stop || stop.Token != token ||
                _snapshot is not { Problem: PreparationProblem.None, Run: { Status: PreparationStatus.Running } run })
                return;

            // Keep the worker's process slot until it drains. Cancellation rejects later worker commits.
            var priorLimit = budget.StopReason;
            _ = stop.CancelAsync();
            try
            {
                var limit = priorLimit == PreparationLimit.None ? PreparationLimit.Time : priorLimit;
                var partial = run.Recover(limit) with
                {
                    ActiveMs = Budget.MaxActiveMs,
                    UnobservedMs = run.UnobservedMs + Budget.MaxActiveMs - run.ActiveMs
                };
                Commit(Finish(MarkLimit(partial, limit)), working: false, allowStopped: true, draining: true);
            }
            catch (Exception)
            {
                Publish(new(_snapshot.Run, PreparationProblem.Save, false, Draining: true));
            }
            finally { completion.TrySetResult(); }
        }
    }

    private static PreparationRun MarkLimit(PreparationRun run, PreparationLimit limit)
    {
        var decided = run.Results.Select(root => root.Id).ToHashSet(StringComparer.Ordinal);
        return run with
        {
            Machine = run.Machine ?? new([], true), Limit = limit,
            Results = [.. run.Results, .. run.Plan.Where(root => !decided.Contains(root.Id))
                .Select(root => RootResult.Skip(root.Id, RootReason.Limit) with { Limit = limit })]
        };
    }

    private PreparationRun Finish(PreparationRun run)
    {
        var completed = _time.GetUtcNow();
        return run with { Status = PreparationStatus.Measured, Phase = PreparationPhase.Compose,
            Completed = completed < run.Started ? run.Started : completed };
    }

    private void MeasureWave(RootPlan[] wave, PreparationMachineFacts machine, Budget budget, CancellationToken token,
        Action<RootPlan, RootResult> commit)
    {
        ExceptionDispatchInfo? failure = null;
        void Measure(RootPlan root)
        {
            if (token.IsCancellationRequested || budget.Stopped) return;
            RootResult result;
            try { result = work.Measure(root, machine, budget, token); }
            catch (Exception) { result = RootResult.Skip(root.Id, RootReason.Failed); }
            try { commit(root, result); }
            catch (Exception error) { Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(error), null); }
        }
        if (wave.Length == 1) Measure(wave[0]);
        else
        {
            var second = new Thread(() => Measure(wave[1])) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            second.Start();
            try { Measure(wave[0]); }
            finally { second.Join(); }
        }
        failure?.Throw();
    }

    private void WaitForPressure(PreparationRun run) => Commit(run with
        { Status = PreparationStatus.Paused, Pause = PreparationPause.Pressure, PausedAt = _time.GetUtcNow() }, working: false,
            draining: !_current.IsCompleted);

    private void EndInterrupted(PreparationRun run) => Commit(run with
    {
        Status = _cancel ? PreparationStatus.Cancelled : PreparationStatus.Paused,
        Pause = _cancel ? PreparationPause.None : _pause, PausedAt = _cancel ? null : _time.GetUtcNow()
    }, working: false, allowStopped: true, draining: !_current.IsCompleted);

    private bool Commit(PreparationRun run, bool working = true, bool replace = false, bool allowStopped = false,
        bool draining = false)
    {
        lock (_gate)
        {
            if (!allowStopped && !_current.IsCompleted && _stop?.IsCancellationRequested == true) return false;
            bool saved = store.Save(run, replace);
            Publish(saved ? new(run, PreparationProblem.None, working, draining)
                : new(_snapshot.Run, PreparationProblem.Save, false, draining || !_current.IsCompleted));
            return saved;
        }
    }

    private void Publish(PreparationSnapshot next)
    {
        _snapshot = next;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Interrupt(PreparationPause.Exiting);
            _disposed = true;
            Changed = null;
        }
        // Never abort a worker inside a native operation. Its durable reservation survives a forced exit.
        if (_current.Wait(TimeSpan.FromMilliseconds(500))) _stop?.Dispose();
    }
}
