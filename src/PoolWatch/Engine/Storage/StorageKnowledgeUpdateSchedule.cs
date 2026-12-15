using System.Buffers.Binary;
using System.Security;

namespace PoolWatch.Engine.Storage;

/// <summary>Runs the existing catalogue check from the tray, only while its separate setting allows it.</summary>
internal sealed class StorageKnowledgeUpdateSchedule : IDisposable
{
    internal const string StateName = "storage-knowledge-check.bin";
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private readonly AppPaths _paths;
    private readonly IStorageCatalogueUpdates _checker;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private long _since;
    private TimeSpan _wait = TimeSpan.FromMinutes(3);
    private CancellationTokenSource? _active;
    private Task? _cancellation;
    private Task _pending = Task.CompletedTask;
    private bool _disposed;

    public StorageKnowledgeUpdateSchedule(AppPaths paths) : this(paths, new StorageCatalogueUpdates(paths), TimeProvider.System) { }

    internal StorageKnowledgeUpdateSchedule(AppPaths paths, IStorageCatalogueUpdates checker, TimeProvider clock)
    {
        _paths = paths;
        _checker = checker;
        _clock = clock;
        _since = clock.GetTimestamp();
    }

    internal Task Pending { get { lock (_gate) return _pending; } }

    /// <summary>The tray supplies current consent and whether updates can run outside the setup and preparation views.</summary>
    public void Tick(bool allowed)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (!allowed)
            {
                CancelActive();
                return;
            }
            if (_active is not null || _clock.GetElapsedTime(_since) < _wait) return;
            var attempt = new CancellationTokenSource();
            _active = attempt;
            _pending = Task.Run(() => CheckAsync(attempt));
        }
    }

    private async Task CheckAsync(CancellationTokenSource attempt)
    {
        TimeSpan wait = TimeSpan.Zero;
        try
        {
            CancellationToken stop = attempt.Token;
            stop.ThrowIfCancellationRequested();
            wait = Claim(_clock.GetUtcNow().UtcDateTime, stop);
            if (wait != TimeSpan.Zero) return;
            wait = Interval;
            stop.ThrowIfCancellationRequested();
            await _checker.CheckAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
        finally
        {
            Task? cancellation;
            lock (_gate)
            {
                _since = _clock.GetTimestamp();
                _wait = wait;
                _active = null;
                cancellation = _cancellation;
                _cancellation = null;
            }
            try
            {
                if (cancellation is not null) await cancellation.ConfigureAwait(false);
            }
            finally { attempt.Dispose(); }
        }
    }

    /// <summary>The numeric timestamp is kept across restarts, including failed network checks.</summary>
    private TimeSpan Claim(DateTime now, CancellationToken stop)
    {
        try
        {
            stop.ThrowIfCancellationRequested();
            string cache = _paths.EnsureDir(Path.Combine(_paths.DataRoot, "cache"));
            string file = _paths.Guard.CheckReal(Path.Combine(cache, StateName));
            // Keep an exclusive handle through the read and write so tray sessions cannot both claim the day.
            using var stream = NoWaitOpen.Open(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Span<byte> state = stackalloc byte[sizeof(long)];
            if (stream.Length != 0)
            {
                long ticks = stream.Length == state.Length &&
                    stream.ReadAtLeast(state, state.Length, throwOnEndOfStream: false) == state.Length
                    ? BinaryPrimitives.ReadInt64LittleEndian(state) : 0;
                // A torn timestamp still sets a conservative floor, then the next claim repairs it.
                DateTime last = ticks is > 0 && ticks <= DateTime.MaxValue.Ticks
                    ? new DateTime(ticks, DateTimeKind.Utc) : File.GetLastWriteTimeUtc(stream.SafeFileHandle);
                var elapsed = now - last;
                if (elapsed < TimeSpan.Zero) return Interval;
                if (elapsed < Interval) return Interval - elapsed;
            }

            stop.ThrowIfCancellationRequested();
            stream.Position = 0;
            BinaryPrimitives.WriteInt64LittleEndian(state, now.Ticks);
            stream.Write(state);
            stream.SetLength(state.Length);
            stream.Flush(flushToDisk: true);
            return TimeSpan.Zero;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return Interval;
        }
    }

    private void CancelActive()
    {
        if (_active is not null) _cancellation ??= _active.CancelAsync();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CancelActive();
        }
    }
}
