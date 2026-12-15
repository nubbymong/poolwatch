using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

/// <summary>One allowance per run, shared by workers. A queue refusal affects only that root.</summary>
internal sealed class Budget
{
    internal const long MaxEntries = 2_000_000, MaxActiveMs = 60_000, MaxMemory = 32 * 1024 * 1024;
    internal const int MaxQueue = 100_000, MaxPathBytes = 8 * 1024 * 1024, MaxChildren = 10_000;
    internal const int MaxDepth = 6, MaxLeaders = 5, BatchEntries = 256, BatchMs = 20;

    private readonly Lock _gate = new();
    private readonly Func<long> _clock;
    private readonly Func<bool> _headroom;
    private readonly CancellationToken _token;
    private readonly long _started;
    private readonly long _priorMs;
    private long _entries;
    private int _stop;
    private int _paths, _bytes;

    public Budget(long entries = 0, long activeMs = 0, Func<long>? clock = null, Func<bool>? headroom = null,
        CancellationToken token = default)
    {
        if (entries is < 0 or > MaxEntries || activeMs is < 0 or > MaxActiveMs)
            throw new ArgumentOutOfRangeException(nameof(entries));
        _entries = entries;
        _priorMs = activeMs;
        _clock = clock ?? (() => Environment.TickCount64);
        _started = _clock();
        _headroom = headroom ?? (() => true);
        _token = token;
    }

    public long Entries => Interlocked.Read(ref _entries);
    public long ElapsedMs => Math.Min(MaxActiveMs, _priorMs + Math.Max(0, _clock() - _started));
    public PreparationLimit StopReason => (PreparationLimit)Volatile.Read(ref _stop);
    public bool Stopped => StopReason != PreparationLimit.None;

    // Also used with zero before and after a blocking call. The first stop wins.
    public bool TryTake(int count)
    {
        if (count is < 0 or > BatchEntries) throw new ArgumentOutOfRangeException(nameof(count));
        if (Stopped) return false;
        if (_token.IsCancellationRequested) return Stop(PreparationLimit.Interrupted);
        if (ElapsedMs >= MaxActiveMs) return Stop(PreparationLimit.Time);
        if (!_headroom()) return Stop(PreparationLimit.Memory);
        while (true)
        {
            long before = Entries;
            if (before >= MaxEntries || count > MaxEntries - before) return Stop(PreparationLimit.Entries);
            if (Interlocked.CompareExchange(ref _entries, before + count, before) == before) return true;
        }
    }

    // Live time, memory and cancellation checks are performed at the surrounding batch boundaries.
    public bool TryTakeEntry()
    {
        while (!Stopped)
        {
            long before = Entries;
            if (before >= MaxEntries) return Stop(PreparationLimit.Entries);
            if (Interlocked.CompareExchange(ref _entries, before + 1, before) == before) return !Stopped;
        }
        return false;
    }

    private bool Stop(PreparationLimit reason)
    {
        Interlocked.CompareExchange(ref _stop, (int)reason, 0);
        return false;
    }

    public PreparationLimit ReservePath(int bytes)
    {
        if (bytes <= 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        lock (_gate)
        {
            if (_paths == MaxQueue) return PreparationLimit.Queue;
            if (bytes > MaxPathBytes - _bytes) return PreparationLimit.PathBytes;
            _paths++;
            _bytes += bytes;
            return PreparationLimit.None;
        }
    }

    public void ReleasePath(int bytes)
    {
        lock (_gate)
        {
            if (_paths == 0 || bytes <= 0 || bytes > _bytes) throw new InvalidOperationException();
            _paths--;
            _bytes -= bytes;
        }
    }
}
