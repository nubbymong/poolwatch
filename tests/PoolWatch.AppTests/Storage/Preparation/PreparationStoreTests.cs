using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.AppTests;

public sealed class PreparationStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "preparation-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private Guid _generation = Guid.NewGuid();
    private string _account = "Fixture account";
    private PreparationStore Open() => new(_paths, () => _account, () => _generation);
    public PreparationStoreTests() => _paths = new AppPaths(_root, null, secure: false);

    private static PreparationRun Paused() => PreparationRun.Begin(Guid.NewGuid(), DateTimeOffset.UnixEpoch,
        "2026-01-01.1", new string('a', 64), [new("example", PreparationPhase.Caches, 1, "Cache")]) with
    {
        Status = PreparationStatus.Paused, Pause = PreparationPause.User, Entries = 300, ActiveMs = 300
    };

    [Fact]
    public void UserPauseSurvivesRestartAndReinstallResetsOnlyStorage()
    {
        var store = Open();
        Assert.Equal(PreparationLoad.Pending, store.Load().State);
        var paused = Paused();
        Assert.True(store.Save(paused));
        Assert.Equal(PreparationPause.User, Open().Load().Run!.Pause);
        Assert.Equal(300, Open().Load().Run!.Entries);
        string other = Path.Combine(_root, "memory.json");
        File.WriteAllText(other, "unchanged");
        File.WriteAllText(store.Baseline + ".previous", "old");
        string orphan = store.Baseline + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(orphan, "orphan");
        File.WriteAllText(store.Baseline + ".other.tmp", "other");
        File.WriteAllText(store.Baseline + ".tmp", "old");
        File.WriteAllText(store.Baseline, "old");
        File.WriteAllText(store.FilePath + ".tmp", "old");
        _generation = Guid.NewGuid();
        Assert.False(store.Save(paused));
        Assert.Equal(PreparationLoad.Pending, Open().Load().State);
        Assert.False(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.Baseline + ".tmp"));
        Assert.False(File.Exists(store.Baseline + ".previous"));
        Assert.False(File.Exists(orphan));
        Assert.True(File.Exists(store.Baseline + ".other.tmp"));
        Assert.False(File.Exists(store.Baseline));
        Assert.Equal("unchanged", File.ReadAllText(other));
    }

    [Fact]
    public void CannotResumeAfterSwitchOrOverwriteNewerRecord()
    {
        var first = Open();
        first.Load();
        var second = Open();
        second.Load();
        Assert.True(first.Save(Paused()));
        Assert.False(second.Save(Paused()));
        Assert.Equal(PreparationPause.User, Open().Load().Run?.Pause);
        _account = "Another account";
        Assert.False(first.Save(Paused()));
        Assert.Equal(PreparationLoad.Pending, Open().Load().State);
    }

    [Fact]
    public void AFailedStopWriteCannotRestoreAnEarlierRunningPermission()
    {
        var store = Open();
        store.Load();
        var paused = Paused();
        var running = paused with { Status = PreparationStatus.Running, Pause = PreparationPause.None };
        Assert.True(store.Save(running));
        using (File.Open(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(store.Save(paused));
        var restarted = Open();
        Assert.Equal(PreparationLoad.Corrupt, restarted.Load().State);
        Assert.False(restarted.Save(running));
        Assert.True(restarted.Save(running with { RunId = Guid.NewGuid() }, replaceCorrupt: true));
        Assert.Equal(PreparationLoad.Saved, Open().Load().State);
    }

    [Fact]
    public void RefusesUnknownMissingDuplicateAndOversizeDataWithoutRestoringConsent()
    {
        var store = Open();
        store.Load();
        Assert.True(store.Save(Paused()));
        string valid = File.ReadAllText(store.FilePath);
        foreach (string malformed in new[] { "{}", "{\"version\":1," + valid[1..], "{\"extra\":0," + valid[1..],
            valid.Replace("\"entries\":300", "\"entries\":-1"), valid.Replace("\"reservedMs\":0,", ""),
            valid.Replace("\"inFlight\":[],", ""), new string('x', 262145) })
        {
            File.WriteAllText(store.FilePath, malformed);
            var load = Open().Load();
            Assert.Equal(PreparationLoad.Corrupt, load.State);
            Assert.Null(load.Run);
        }
    }

    [Fact]
    public void AnOrphanIsNeverAnAuthorityForResuming()
    {
        var store = Open();
        store.Load();
        Assert.True(store.Save(Paused()));
        File.Move(store.FilePath, store.FilePath + ".tmp");
        Assert.Equal(PreparationLoad.Pending, Open().Load().State);
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void FailedResetIsRetriedBeforeAcknowledgement()
    {
        var store = Open();
        store.Load();
        Assert.True(store.Save(Paused()));
        _generation = Guid.NewGuid();
        using (File.Open(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(PreparationLoad.Unavailable, Open().Load().State);
        Assert.Equal(PreparationLoad.Pending, Open().Load().State);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void ActivationRequiresCompletedMoveAndTheCorrectExecutable(bool staged, bool current, bool expected)
    {
        var id = Guid.NewGuid();
        string file = new('1', 48);
        string stamp = $"{id:N}\n1.2.0-beta.3\n{file}\n20261214010203004";
        Assert.Equal(expected ? id : (Guid?)null, PoolWatch.Engine.Storage.BetaInstallGeneration.Activated(stamp,
            "1.2.0-beta.3", true, _ => staged, () => current ? file : new string('0', 48)));
    }

    [Fact]
    public void RecoveryRetainsCommittedPartialRootAndChargesOnlyUnfinishedReservation()
    {
        var run = Paused() with
        {
            Pause = PreparationPause.None, Status = PreparationStatus.Running,
            Plan = [.. Paused().Plan, new("next", PreparationPhase.Caches, 1, "Cache")],
            Results = [new("example", 'C', RootStatus.Partial, RootReason.Limit,
                PreparationLimit.Depth, 30, 42, null, false, 0, 0, 0, 200)],
            InFlight = ["next"], ReservedEntries = 400, ReservedMs = 750
        };
        var store = Open();
        store.Load();
        Assert.True(store.Save(run));
        var recovered = Open().Load().Run!.Recover();
        Assert.Equal(700, recovered.Entries);
        Assert.Equal(1050, recovered.ActiveMs);
        Assert.Equal(300, recovered.Coverage.Entries);
        Assert.Equal(300, recovered.Coverage.ActiveMs);
        Assert.Equal(42, Assert.Single(recovered.Results, root => root.Id == "example").Bytes);
        Assert.Equal(RootStatus.Interrupted, Assert.Single(recovered.Results, root => root.Id == "next").Status);
        Assert.Equal(1, recovered.Coverage.Interrupted);
        Assert.True(recovered.Valid());
        Assert.Equal(recovered, recovered.Recover());
    }

    [Fact]
    public void Running_checkpoint_requires_live_reservations_and_a_measurement_phase()
    {
        var dispatched = Paused() with
        {
            Status = PreparationStatus.Running, Pause = PreparationPause.None, Phase = PreparationPhase.Caches,
            InFlight = ["example"], ReservedEntries = 10, ReservedMs = 100
        };
        Assert.True(dispatched.Valid());
        Assert.False((dispatched with { ReservedEntries = 0 }).Valid());
        Assert.False((dispatched with { ReservedMs = 0 }).Valid());
        Assert.False((dispatched with { Phase = PreparationPhase.Consistency }).Valid());
        Assert.True((dispatched with { Entries = Budget.MaxEntries, ReservedEntries = 0 }).Valid());
        Assert.True((dispatched with { ActiveMs = Budget.MaxActiveMs, ReservedMs = 0 }).Valid());
    }
    public void Dispose() => Directory.Delete(_root, true);
}
