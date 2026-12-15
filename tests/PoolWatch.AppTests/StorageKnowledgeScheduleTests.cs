using PoolWatch.Engine;
using PoolWatch.Engine.Storage;
using PoolWatch.Ui;

namespace PoolWatch.AppTests;

public sealed class StorageKnowledgeScheduleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-knowledge-schedule-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();

    [Fact]
    public async Task NoConsentOrBusyViewStartsNothingAndAnAllowedTickRunsOffTheCaller()
    {
        var paths = Paths();
        var fake = new Checker(block: true);
        using var schedule = new StorageKnowledgeUpdateSchedule(paths, fake, _clock);
        schedule.Tick(true);
        Assert.Equal(0, fake.Calls);
        _clock.Advance(TimeSpan.FromMinutes(4));
        schedule.Tick(false);
        Assert.Equal(0, fake.Calls);
        Assert.False(File.Exists(Path.Combine(paths.CacheDir, StorageKnowledgeUpdateSchedule.StateName)));
        int caller = await Task.Factory.StartNew(() =>
        {
            schedule.Tick(true);
            return Environment.CurrentManagedThreadId;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        int callback = await fake.FirstCall.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(caller, callback);
        schedule.Tick(true);
        Assert.Equal(1, fake.Calls);
        schedule.Tick(false);
        await schedule.Pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fake.Cancelled);
    }

    [Fact]
    public async Task AnAttemptKeepsTheDailySpacingAcrossRestart()
    {
        var paths = Paths();
        _clock.Advance(TimeSpan.FromMinutes(4));
        var first = new Checker();
        using (var schedule = new StorageKnowledgeUpdateSchedule(paths, first, _clock))
        {
            _clock.Advance(TimeSpan.FromMinutes(4));
            schedule.Tick(true);
            await schedule.Pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, first.Calls);
        }

        var second = new Checker();
        using var restarted = new StorageKnowledgeUpdateSchedule(paths, second, _clock);
        _clock.Advance(TimeSpan.FromMinutes(4));
        restarted.Tick(true);
        await restarted.Pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, second.Calls);
        _clock.Advance(TimeSpan.FromDays(1));
        restarted.Tick(true);
        await restarted.Pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, second.Calls);
    }

    [Fact]
    public async Task ADamagedTimestampWaitsUntilDueThenRecovers()
    {
        var paths = Paths();
        string state = Path.Combine(paths.EnsureDir(paths.CacheDir), StorageKnowledgeUpdateSchedule.StateName);
        File.WriteAllBytes(state, [0x42]);
        File.SetLastWriteTimeUtc(state, _clock.GetUtcNow().UtcDateTime);

        var checker = new Checker();
        using var schedule = new StorageKnowledgeUpdateSchedule(paths, checker, _clock);
        _clock.Advance(TimeSpan.FromMinutes(4));
        schedule.Tick(true);
        await schedule.Pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, checker.Calls);
        _clock.Advance(TimeSpan.FromDays(1));
        schedule.Tick(true);
        await schedule.Pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, checker.Calls);
        Assert.Equal(sizeof(long), new FileInfo(state).Length);
    }

    [Fact]
    public void ExistingReleaseConsentDoesNotOptIntoKnowledgeAndTheNewChoiceAppliesOnSave()
    {
        var stored = PoolWatch.Core.Settings.Parse("""{"checkForUpdates":true}""");
        Assert.True(stored.CheckForUpdates);
        Assert.False(stored.CheckForStorageKnowledgeUpdates);
        var fields = new SimpleSettingsFields();
        fields.Fill(SimpleSettings.From(stored));
        Assert.False(fields.StorageKnowledgeUpdates.Checked);
        fields.StorageKnowledgeUpdates.Checked = true;
        Assert.True(fields.Values().ApplyTo(stored, out _));
        var saved = PoolWatch.Core.Settings.Parse(stored.ToJson());
        Assert.True(saved.CheckForStorageKnowledgeUpdates);
        var shown = AtOnceSettings.Of(stored);
        var edited = shown with { CheckForStorageKnowledgeUpdates = false };
        var running = AtOnceSettings.Of(new PoolWatch.Core.Settings { CheckForUpdates = false, CheckForStorageKnowledgeUpdates = true });
        AtOnceSettings.ToApply(shown, edited, running).ApplyTo(saved);
        Assert.False(saved.CheckForStorageKnowledgeUpdates);
        Assert.False(saved.CheckForUpdates);
    }

    private AppPaths Paths() => new(Path.Combine(_root, "data"), outDir: null, secure: false);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(GetTimestamp());
        public void Advance(TimeSpan time) => Interlocked.Add(ref _ticks, time.Ticks);
    }

    private sealed class Checker(bool block = false) : IStorageCatalogueUpdates
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public TaskCompletionSource<int> FirstCall { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }

        public async Task<StorageCatalogueUpdateResult> CheckAsync(CancellationToken stop)
        {
            Interlocked.Increment(ref _calls);
            FirstCall.TrySetResult(Environment.CurrentManagedThreadId);
            try
            {
                if (block) await Task.Delay(Timeout.Infinite, stop);
                return new(StorageCatalogueUpdateOutcome.Current, null);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
        }

    }
}
