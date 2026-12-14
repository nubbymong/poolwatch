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
        _saved = AccountUnavailable ? new StorageBaseline() : store.Load();
        State = StorageReview.WithdrawObsoleteRequest(_saved);
    }

    public StorageBaseline State { get; private set; }
    public string Error { get; private set; } = "";
    public bool Upgrade { get; }
    public bool Busy { get; private set; }
    public bool AccountUnavailable => _store.AccountUnavailable;
    public bool LoadFailed => _store.LoadFailed;
    private bool Blocked => AccountUnavailable || LoadFailed;
    public bool CanBack => !Blocked && !Busy && State.Step != StorageStep.Confirmed && Visits.Length > 0;
    public StorageStep[] Visits => State.Trail ?? LegacyVisits(State);
    internal Func<string, bool>? ConfirmDiscard { get; set; }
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
        var trail = Visits;
        return Commit(State with { Step = trail[^1], Trail = trail[..^1] }, requireSave: true);
    }

    private static StorageStep[] LegacyVisits(StorageBaseline state)
    {
        // Beta 2 did not record shortcuts. Include only predecessors we know were needed, and
        // use InstalledApps for a local summary that could have used the old early review link.
        if (!Enum.IsDefined(state.Step) || state.Step == StorageStep.Confirmed) return [];
        var trail = new List<StorageStep>();
        StorageStep step = state.Step;
        while (step != StorageStep.Welcome)
        {
            step = step switch
            {
                StorageStep.Invitation => StorageStep.Welcome,
                StorageStep.Review when state.PlanConfirmed => StorageStep.AgentCheck,
                StorageStep.Review => StorageStep.InstalledApps,
                _ => step - 1,
            };
            trail.Add(step);
        }
        trail.Reverse();
        return [.. trail];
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
        if (_disposed || Blocked || Busy) return;
        if (State.Step is StorageStep.CurrentUse && !State.PlanConfirmed ||
            State.Step is StorageStep.InstalledApps && State.Inventory is { Rows.Length: 0 })
            GoTo(StorageStep.Review);
        else if (State.Step == StorageStep.AgentCheck && MayDiscardAnswer())
            Forward(StorageReview.Consent(State, false) with { Agent = AgentChoice.None }, StorageStep.Review, requireSave: true);
    }

    private bool MayDiscardAnswer() => State.Findings.Length == 0 ||
        ConfirmDiscard?.Invoke("This will discard the accepted agent answer. Keep it or discard it?") == true;

    public bool StartAgain(Func<bool> confirm)
    {
        if (_disposed || !CanStartAgain || !confirm()) return false;
        if (_disposed || !CanStartAgain) return false;
        if (!_store.TryStartAgain())
        {
            Warn("Couldnâ€™t start again. Try again or close Storage Watch.");
            return false;
        }
        _saved = new StorageBaseline();
        State = new StorageBaseline { Step = StorageStep.Invitation, Trail = [] };
        Warn("");
        return true;
    }

    public void SetUse(string variantId, ToolUse use)
    {
        if (_disposed || Blocked || Busy || State.Step != StorageStep.CurrentUse) return;
        var changed = StorageReview.SetUse(State, variantId, use);
        if (changed == State && State.Findings.Length > 0 && State.SupersededReview is not null)
        {
            var replacement = StorageReview.SetUse(State, variantId, use, replaceSuperseded: true);
            if (replacement != State && MayReplaceSuperseded()) changed = replacement;
        }
        Update(changed, requireSave: changed.SupersededReview != State.SupersededReview);
    }

    public void SelectAgent(AgentChoice agent)
    {
        if (_disposed || Blocked || Busy || State.Step != StorageStep.AgentCheck || State.Agent == agent ||
            (agent != AgentChoice.None && !StorageReview.Eligible(State, agent)) || !MayDiscardAnswer()) return;
        Update(StorageReview.SelectAgent(State, agent), requireSave: true);
    }

    public void Consent(bool confirmed)
    {
        if (_disposed || Blocked || Busy || State.Step != StorageStep.AgentCheck ||
            State.PlanConfirmed == confirmed || (!confirmed && !MayDiscardAnswer())) return;
        Update(StorageReview.Consent(State, confirmed), requireSave: true);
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
                        Forward(State with { Findings = findings }, StorageStep.Review, requireSave: true);
                    else
                        Warn(error);
                }
                else
                    GoTo(StorageStep.Review);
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
                    StorageStep.CurrentUse => StorageStep.AgentCheck,
                    _ => State.Step,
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
        if (State.Environment is { } old)
        {
            if (facts.Partial && facts.Drives.Length + facts.Linux.Length == 0 && old.Drives.Length + old.Linux.Length > 0)
            {
                Warn("The new check could not read any records. Next shows the earlier results.");
                return;
            }
            if (old.Partial == facts.Partial && old.ObservationRevision == facts.ObservationRevision &&
                old.Drives.SequenceEqual(facts.Drives) && old.Linux.SequenceEqual(facts.Linux))
            {
                Forward(State with { Environment = facts }, StorageStep.EnvironmentFacts);
                return;
            }
        }
        if (TrySupersede(StorageReviewChange.EnvironmentRechecked, out var changed))
            Forward(changed with { Environment = facts }, StorageStep.EnvironmentFacts, requireSave: State.Findings.Length > 0);
    }

    private void AcceptInventory(InstallationInventory inventory)
    {
        if (State.Inventory is { } old)
        {
            if (inventory.Partial && inventory.Rows.Length == 0 && old.Rows.Length > 0)
            {
                Warn("The new check could not read any installations. Next shows the earlier results.");
                return;
            }
            if (old.Partial == inventory.Partial && old.ObservationRevision == inventory.ObservationRevision &&
                old.Rows.Length == inventory.Rows.Length && old.Rows.Zip(inventory.Rows).All(pair =>
                    (pair.First with { Evidence = pair.Second.Evidence }) == pair.Second &&
                    pair.First.Evidence.SequenceEqual(pair.Second.Evidence)))
            {
                Forward(State with { Inventory = inventory }, StorageStep.InstalledApps);
                return;
            }
        }
        if (!TrySupersede(StorageReviewChange.InventoryRechecked, out var changed)) return;

        var usage = State.Usage.Where(answer => inventory.Rows.Any(row => row.VariantId == answer.Key))
            .ToDictionary(answer => answer.Key, answer => answer.Value, StringComparer.Ordinal);
        Forward(changed with { Inventory = inventory, Usage = usage, Agent = AgentChoice.None },
            StorageStep.InstalledApps, requireSave: State.Findings.Length > 0);
    }

    private bool TrySupersede(StorageReviewChange reason, out StorageBaseline changed)
    {
        bool replace = State.Findings.Length > 0 && State.SupersededReview is not null;
        changed = State;
        if (replace && !MayReplaceSuperseded() || _disposed) return false;
        changed = StorageReview.Supersede(State, reason, replace);
        return State.Findings.Length == 0 || changed != State;
    }

    private bool MayReplaceSuperseded() =>
        ConfirmDiscard?.Invoke("This will replace the earlier agent answer in your saved setup. Keep the earlier answer or discard it?") == true;

    private void Update(StorageBaseline state, bool requireSave = false)
    {
        if (state != State && !_disposed) Commit(state, requireSave);
    }

    private void GoTo(StorageStep step)
    {
        if (step != State.Step) Forward(State, step);
    }

    private void Forward(StorageBaseline state, StorageStep step, bool requireSave = false)
    {
        if (!_disposed) Commit(state with { Step = step, Trail = [.. Visits, State.Step] }, requireSave);
    }

    private bool Commit(StorageBaseline state, bool requireSave = false)
    {
        if (requireSave)
        {
            if (!_store.Save(state))
            {
                Warn(_store.LoadFailed ? Unreadable : SaveError);
                return false;
            }
            _saved = state;
        }
        State = state;
        bool saved = Save();
        Warn(saved ? "" : _store.LoadFailed ? Unreadable : SaveError);
        return saved;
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
