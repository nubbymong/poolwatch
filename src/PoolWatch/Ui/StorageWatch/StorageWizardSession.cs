using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>The saved Storage Watch walkthrough. Discovery reads require an explicit action on a preflight.</summary>
internal sealed class StorageWizardSession : IDisposable
{
    private const string SaveError = "Your progress could not be saved. Try again before closing Storage Watch.";
    private const string Unreadable = "Your saved setup could not be read. Close Storage Watch and reopen it to try again, or choose Start again.";
    private readonly IStorageDiscovery _discovery;
    private readonly IStorageStore _store;
    private readonly Func<DateTime> _utcNow;
    private readonly CancellationTokenSource _stop = new();
    private StorageBaseline _saved;
    private bool _disposed;

    public StorageWizardSession(IStorageDiscovery discovery, IStorageStore store, bool upgrade, Func<DateTime>? utcNow = null)
    {
        _discovery = discovery;
        _store = store;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Upgrade = upgrade;
        State = _saved = AccountUnavailable ? new StorageBaseline() : store.Load();
    }

    public StorageBaseline State { get; private set; }
    public string Error { get; private set; } = "";
    public bool Upgrade { get; }
    public bool Busy { get; private set; }
    public bool AccountUnavailable => _store.AccountUnavailable;
    public bool LoadFailed => _store.LoadFailed;
    private bool Blocked => AccountUnavailable || LoadFailed;
    public bool CanBack => !Blocked && !Busy && State.Step is not (StorageStep.Welcome or StorageStep.Confirmed);
    public bool CanCheckAgain => !Blocked && !Busy && (State.Step == StorageStep.Environment && State.Environment is not null ||
        State.Step == StorageStep.FindApps && State.Inventory is not null);
    public bool CanStartAgain => !AccountUnavailable && !Busy && (State.Step == StorageStep.Confirmed || LoadFailed) && _store.CanStartAgain;
    public bool CanOpenAgentReview => !Blocked && !Busy && State.Step == StorageStep.CurrentUse &&
        (StorageReview.Eligible(State, AgentChoice.Codex) || StorageReview.Eligible(State, AgentChoice.ClaudeCode));
    public bool CanPreview => !Blocked && State.Step == StorageStep.AgentCheck && State.PlanConfirmed &&
        State.RequestId.Length > 0 && State.Findings.Length == 0 && StorageReview.Eligible(State, State.Agent);
    public bool NeedsResponse => State.Step == StorageStep.AgentCheck && State.Findings.Length == 0;
    public bool CanAdvance => !Blocked && !Busy && State.Step != StorageStep.Confirmed &&
        (!NeedsResponse || (CanPreview && State.PreviewedRequestId == State.RequestId));
    public event Action? Changed;

    public bool Back()
    {
        if (_disposed || !CanBack) return false;
        GoTo(State.Step switch
        {
            StorageStep.Purpose or StorageStep.Invitation => StorageStep.Welcome,
            StorageStep.DriveProblem => StorageStep.Purpose,
            StorageStep.DriveActivity => StorageStep.DriveProblem,
            StorageStep.Causes => StorageStep.DriveActivity,
            StorageStep.Overview => StorageStep.Causes,
            StorageStep.Environment => StorageStep.Invitation,
            StorageStep.EnvironmentFacts => StorageStep.Environment,
            StorageStep.FindApps => StorageStep.EnvironmentFacts,
            StorageStep.InstalledApps => StorageStep.FindApps,
            StorageStep.CurrentUse => StorageStep.InstalledApps,
            StorageStep.AgentCheck => StorageStep.CurrentUse,
            StorageStep.Review when State.PlanConfirmed => StorageStep.AgentCheck,
            StorageStep.Review when State.Inventory is { Rows.Length: 0 } => StorageStep.InstalledApps,
            _ => StorageStep.CurrentUse,
        });
        return true;
    }

    public bool OpenDetails()
    {
        if (_disposed || Blocked || State.Step != StorageStep.Welcome) return false;
        GoTo(StorageStep.Purpose);
        return true;
    }

    public void SkipToSetup()
    {
        if (!_disposed && !Blocked && State.Step is StorageStep.Purpose or StorageStep.DriveProblem or StorageStep.DriveActivity or
            StorageStep.Causes or StorageStep.Overview)
            GoTo(StorageStep.Invitation);
    }

    public bool OpenAgentReview()
    {
        if (_disposed || !CanOpenAgentReview) return false;
        GoTo(StorageStep.AgentCheck);
        return true;
    }

    public void ReviewLocally()
    {
        if (_disposed || Blocked || Busy || State.Step is not (StorageStep.InstalledApps or StorageStep.CurrentUse or StorageStep.AgentCheck)) return;
        if (State.PlanConfirmed && State.Step != StorageStep.AgentCheck) return;
        Commit(StorageReview.Consent(State, false) with { Step = StorageStep.Review, Agent = AgentChoice.None });
    }

    public bool StartAgain(Func<bool> confirm)
    {
        if (_disposed || !CanStartAgain || !confirm()) return false;
        if (_disposed || !CanStartAgain) return false;
        if (!_store.TryStartAgain())
        {
            Warn("Couldn’t start again. Try again or close Storage Watch.");
            return false;
        }
        _saved = new StorageBaseline();
        State = new StorageBaseline { Step = StorageStep.Invitation };
        Warn("");
        return true;
    }

    public void SetUse(string variantId, ToolUse use)
    {
        if (!_disposed && !Blocked && State.Step == StorageStep.CurrentUse) Update(StorageReview.SetUse(State, variantId, use));
    }

    public void SelectAgent(AgentChoice agent)
    {
        if (!_disposed && !Blocked && State.Step == StorageStep.AgentCheck) Update(StorageReview.SelectAgent(State, agent));
    }

    public void Consent(bool confirmed)
    {
        if (!_disposed && !Blocked && State.Step == StorageStep.AgentCheck) Update(StorageReview.Consent(State, confirmed));
    }

    public string PreviewPrompt() => !_disposed && CanPreview ? StorageReview.BuildPrompt(State) : "";

    public void RequestPreviewShown(string requestId)
    {
        if (!_disposed && !Blocked) Update(StorageReview.MarkPreviewed(State, requestId));
    }

    public async Task NextAsync(string response = "")
    {
        if (_disposed || !CanAdvance) return;
        switch (State.Step)
        {
            case StorageStep.InstalledApps when State.Inventory is { Rows.Length: 0 }:
            case StorageStep.CurrentUse when !State.PlanConfirmed:
                ReviewLocally();
                break;
            case StorageStep.Environment when State.Environment is null:
            case StorageStep.FindApps when State.Inventory is null:
                await ReadAsync(State.Step);
                break;
            case StorageStep.AgentCheck:
                if (NeedsResponse)
                {
                    if (StorageReview.TryRead(State, response, out var findings, out var error))
                        Commit(State with { Findings = findings, Step = StorageStep.Review });
                    else
                        Warn(error);
                }
                else
                    Commit(State with { Step = StorageStep.Review });
                break;
            case StorageStep.Review:
                var confirmed = StorageReview.Confirm(State, _utcNow());
                if (confirmed.Step != StorageStep.Confirmed)
                {
                    Warn("This baseline could not be confirmed. Go back to review the results.");
                    break;
                }
                // A failed write keeps Review open. The user can retry without repeating the agent check.
                if (!_store.Save(confirmed))
                {
                    Warn(_store.LoadFailed ? Unreadable : SaveError);
                    break;
                }
                State = _saved = confirmed;
                Warn("");
                break;
            default:
                GoTo(State.Step switch
                {
                    StorageStep.Welcome or StorageStep.Overview => StorageStep.Invitation,
                    StorageStep.Purpose => StorageStep.DriveProblem,
                    StorageStep.DriveProblem => StorageStep.DriveActivity,
                    StorageStep.DriveActivity => StorageStep.Causes,
                    StorageStep.Causes => StorageStep.Overview,
                    StorageStep.Invitation => StorageStep.Environment,
                    StorageStep.Environment => StorageStep.EnvironmentFacts,
                    StorageStep.EnvironmentFacts => StorageStep.FindApps,
                    StorageStep.FindApps => StorageStep.InstalledApps,
                    StorageStep.InstalledApps => StorageStep.CurrentUse,
                    _ => StorageStep.AgentCheck,
                });
                break;
        }
    }

    public Task CheckAgainAsync() => !_disposed && CanCheckAgain ? ReadAsync(State.Step) : Task.CompletedTask;

    private async Task ReadAsync(StorageStep step)
    {
        var token = _stop.Token;
        Busy = true;
        Warn("");
        try
        {
            if (step == StorageStep.Environment)
            {
                var facts = await _discovery.ReadEnvironmentAsync(token);
                if (!token.IsCancellationRequested) AcceptEnvironment(facts);
            }
            else
            {
                var inventory = await _discovery.ReadInstallationsAsync(token);
                if (!token.IsCancellationRequested) AcceptInventory(inventory);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested) Warn("This check could not finish. You can try again or save for later.");
        }
        finally
        {
            Busy = false;
            if (!_disposed) Changed?.Invoke();
        }
    }

    private void AcceptEnvironment(StorageEnvironment facts)
    {
        const StorageStep step = StorageStep.EnvironmentFacts;
        if (State.Environment is { } old)
        {
            if (facts.Partial && facts.Drives.Length + facts.Linux.Length == 0 && old.Drives.Length + old.Linux.Length > 0)
            {
                Warn("The new check could not read any records. Next shows the earlier results.");
                return;
            }
            if (old.Partial == facts.Partial && old.Drives.SequenceEqual(facts.Drives) && old.Linux.SequenceEqual(facts.Linux))
            {
                Commit(State with { Step = step, Environment = facts });
                return;
            }
        }
        Commit(new StorageBaseline { Step = step, Environment = facts });
    }

    private void AcceptInventory(InstallationInventory inventory)
    {
        const StorageStep step = StorageStep.InstalledApps;
        if (State.Inventory is { } old)
        {
            if (inventory.Partial && inventory.Rows.Length == 0 && old.Rows.Length > 0)
            {
                Warn("The new check could not read any installations. Next shows the earlier results.");
                return;
            }
            if (old.Partial == inventory.Partial && old.Rows.Length == inventory.Rows.Length &&
                old.Rows.Zip(inventory.Rows).All(pair =>
                    (pair.First with { Evidence = pair.Second.Evidence }) == pair.Second &&
                    pair.First.Evidence.SequenceEqual(pair.Second.Evidence)))
            {
                Commit(State with { Step = step, Inventory = inventory });
                return;
            }
        }
        Commit(new StorageBaseline { Step = step, Environment = State.Environment, Inventory = inventory });
    }

    private void Update(StorageBaseline state)
    {
        if (state == State) return;
        Commit(state);
    }

    private void GoTo(StorageStep step) => Commit(State with { Step = step });

    private void Commit(StorageBaseline state)
    {
        State = state;
        Warn(Save() ? "" : _store.LoadFailed ? Unreadable : SaveError);
    }

    // A visit or close with no changes needs no new write. Never overwrite a previously saved step after a close.
    private bool Save()
    {
        if (_saved == State) return true;
        if (!_store.Save(State)) return false;
        _saved = State;
        return true;
    }

    public bool SaveForLater()
    {
        if (_disposed || Blocked) return true;
        if (Save()) return true;
        Warn(_store.LoadFailed ? Unreadable : SaveError);
        return false;
    }

    private void Warn(string error)
    {
        Error = error;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _stop.Dispose();
    }
}
