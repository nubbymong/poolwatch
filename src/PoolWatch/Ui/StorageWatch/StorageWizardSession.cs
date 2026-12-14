using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>The saved Storage Watch walkthrough. Only Next on a preflight can start a discovery read.</summary>
internal sealed class StorageWizardSession : IDisposable
{
    private const string SaveError = "Your progress could not be saved. Try again or close to return to your last saved step.";
    private const string Unreadable = "AI Dev Companion couldn’t read your saved setup. Close Storage Watch and reopen it to try again. New progress can’t be saved in this window.";
    private readonly IStorageDiscovery _discovery;
    private readonly IStorageStore _store;
    private readonly Func<DateTime> _utcNow;
    private readonly CancellationTokenSource _stop = new();
    private StorageBaseline _saved;
    private string _previewedRequestId = "";
    private bool _disposed;

    public StorageWizardSession(IStorageDiscovery discovery, IStorageStore store, bool upgrade, Func<DateTime>? utcNow = null)
    {
        _discovery = discovery;
        _store = store;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Upgrade = upgrade;
        State = _saved = store.Load();
        if (store.LoadFailed) Error = Unreadable;
    }

    public StorageBaseline State { get; private set; }
    public string Error { get; private set; } = "";
    public bool Upgrade { get; }
    public bool Busy { get; private set; }
    public bool CanBack => !Busy && State.Step is not (StorageStep.Welcome or StorageStep.Confirmed);
    public bool CanCheckAgain => !Busy && (State.Step == StorageStep.Environment && State.Environment is not null ||
        State.Step == StorageStep.FindApps && State.Inventory is not null);
    public bool CanPreview => State.Step == StorageStep.AgentCheck && State.PlanConfirmed &&
        State.RequestId.Length > 0 && State.Findings.Length == 0 && StorageReview.Eligible(State, State.Agent);
    public bool NeedsResponse => State.Step == StorageStep.AgentCheck && State.Findings.Length == 0;
    public bool CanAdvance => !Busy && State.Step != StorageStep.Confirmed &&
        (!NeedsResponse || (CanPreview && _previewedRequestId == State.RequestId));
    public event Action? Changed;

    public bool Back()
    {
        if (_disposed || !CanBack) return false;
        Commit(State with { Step = State.Step - 1 });
        return true;
    }

    public void SetUse(string variantId, ToolUse use)
    {
        if (!_disposed && State.Step == StorageStep.CurrentUse) Update(StorageReview.SetUse(State, variantId, use));
    }

    public void SelectAgent(AgentChoice agent)
    {
        if (!_disposed && State.Step == StorageStep.AgentCheck) Update(StorageReview.SelectAgent(State, agent));
    }

    public void Consent(bool confirmed)
    {
        if (!_disposed && State.Step == StorageStep.AgentCheck) Update(StorageReview.Consent(State, confirmed));
    }

    public string PreviewPrompt()
    {
        if (_disposed || !CanPreview) return "";
        string prompt = StorageReview.BuildPrompt(State);
        if (prompt.Length == 0) return "";
        _previewedRequestId = State.RequestId;
        Changed?.Invoke();
        return prompt;
    }

    public async Task NextAsync(string response = "")
    {
        if (_disposed || !CanAdvance) return;
        switch (State.Step)
        {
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
                    Warn("This review needs a valid response from your chosen agent before it can be confirmed.");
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
                Commit(State with { Step = State.Step + 1 });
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
                Commit(State with { Step = step });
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
                Commit(State with { Step = step });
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

    private void Commit(StorageBaseline state)
    {
        if (state.RequestId != State.RequestId) _previewedRequestId = "";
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
        if (_disposed) return true;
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
