using Microsoft.Win32;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine;
using PoolWatch.Engine.Storage;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>One session per tray lifetime. Windows, menu entries and notices are views of that session.</summary>
internal sealed class PreparationTray : IDisposable
{
    private readonly AppPaths _paths;
    private readonly WindowsPreparationWork _work;
    private readonly PreparationRunner _runner;
    private readonly Func<LivePicture> _pressure;
    private readonly PreparationWindowSize _size = new();
    private readonly StorageKnowledgeUpdateSchedule _knowledge;
    private volatile bool _sleeping;

    public PreparationTray(AppPaths paths, Func<Core.Setup.EnvironmentFacts?> facts, Func<LivePicture> pressure)
    {
        _paths = paths;
        _pressure = pressure;
        _work = new(paths, facts);
        _runner = new(new PreparationStore(paths), _work, pressure);
        _knowledge = new(paths);
    }

    public void Initialise()
    {
        SystemEvents.PowerModeChanged += Power;
        _ = _runner.Initialise();
    }

    private void Power(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _sleeping = true;
            _runner.Sleep();
        }
        else if (e.Mode == PowerModes.Resume) _sleeping = false;
    }

    public StorageOverviewText Overview => PreparationProgress.Summary(_runner.Snapshot);
    public void HoldUpdates() => _knowledge.Tick(false);

    public LocalPreparationForm Viewer()
    {
        HoldUpdates();
        return new(_runner, id => Tool(id)?.DisplayName ?? "Coding tool",
            preview => PreparationFeedback.Save(_paths, preview), _size, behaviour: id => Tool(id)?.TemporaryBehaviour);
    }

    private PreparationHarnessDisplay? Tool(string id) => _runner.Snapshot.Run is { } run
        ? _work.HarnessDisplay(run).FirstOrDefault(h => h.Id == id) : null;

    // Use the existing sampler and its saturation detector. Never run a second system probe.
    internal static LivePicture Load(long? tick, long now, double seconds, bool saturated) =>
        tick is not long sample || sample > now || now - sample > 2 * seconds * 1000
            ? LivePicture.Conservative : saturated ? LivePicture.Busy : LivePicture.Ready;

    internal static bool Recover(PreparationSnapshot snapshot, LivePicture picture) =>
        picture != LivePicture.Busy && snapshot is { Working: false, Draining: false, Problem: PreparationProblem.None,
            Run: { Status: PreparationStatus.Paused, Pause: PreparationPause.Pressure or PreparationPause.Sleep } };

    public string? Tick(bool reportOpen, bool allowUpdates)
    {
        var state = _runner.Snapshot;
        _knowledge.Tick(allowUpdates && !reportOpen && !_sleeping && !state.Working && !state.Draining &&
            state.Run?.Status is not (PreparationStatus.Running or PreparationStatus.Paused));
        if (_sleeping || state.Working || state.Problem != PreparationProblem.None || state.Run is not { } run) return null;
        if (run.Status == PreparationStatus.Paused && Recover(state, _pressure()))
        {
            HoldUpdates();
            _ = _runner.Resume();
            return null;
        }
        return _runner.Acknowledge(run.RunId, reportOpen) ? PreparationProgress.Describe(state) : null;
    }

    public void AddMenu(ContextMenuStrip menu, Action show)
    {
        var open = menu.Items.Add("Storage Watch", null, (_, _) => show());
        var pause = menu.Items.Add("Pause Local Preparation", null, (_, _) => _runner.Pause());
        var resume = menu.Items.Add("Resume Local Preparation", null, (_, _) =>
        {
            HoldUpdates();
            _ = _runner.Resume();
        });
        menu.Opening += (_, _) =>
        {
            var state = _runner.Snapshot;
            open.Visible = state.Problem != PreparationProblem.Loading;
            pause.Visible = state is { Problem: PreparationProblem.None, Run.Status: PreparationStatus.Running }
                or { Problem: PreparationProblem.None, Run.Pause: PreparationPause.Pressure };
            resume.Visible = state is { Problem: PreparationProblem.None, Draining: false, Run.Pause: PreparationPause.User };
        };
    }

    public void Dispose()
    {
        SystemEvents.PowerModeChanged -= Power;
        _runner.Dispose();
        _knowledge.Dispose();
    }
}
