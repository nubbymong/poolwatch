using System.Drawing.Drawing2D;
using System.Reflection;
using System.Text.Json;
using PoolWatch.Core.Storage;
using PoolWatch.Engine;
using PoolWatch.Engine.Storage;
using PoolWatch.Ui;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public class StorageWatchWizardTests
{
    private static readonly DateTime ConfirmedUtc = new(2026, 12, 14, 9, 30, 0, DateTimeKind.Utc);
    private static readonly StorageKnowledge Knowledge = StorageInstallationCatalogue.Parse(File.ReadAllBytes(
        Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath)))!.Knowledge;
    private static readonly StorageEnvironment EnvironmentFacts = new(
        [new("Q:", "Work drive", "ReFS"), new("R:", "Local disk", "NTFS")],
        [new("Example Linux", "WSL 2", "Unknown")], Partial: true) { Knowledge = Knowledge };
    private static readonly InstallationInventory Installations = new(
    [
        new("i001", "v04", "Codex", "Command line", "npm", "Q:", MethodEvidence.Likely, [new("GlobalPackage", null)]),
        new("i002", "v05", "Claude", "Desktop app", "Unknown", "R:", MethodEvidence.Unknown,
            [new("WindowsPackage", null), new("PackageDate", new DateOnly(2025, 4, 3)),
                new("TargetCreated", new DateOnly(2025, 3, 2))]),
    ], Partial: true) { Knowledge = Knowledge };

    [Fact]
    public void AgentChoiceDisplaysTheModelsFromTheSelectedCatalogue()
    {
        byte[] deployed = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath));
        var json = System.Text.Json.Nodes.JsonNode.Parse(deployed)!;
        foreach (var entry in json["agentRecommendations"]!.AsArray())
        {
            var recommendation = entry!.AsObject();
            recommendation["model"] = "Example Model";
            recommendation["effort"] = "High";
        }
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(JsonSerializer.SerializeToUtf8Bytes(json)));
        var state = ForAgent() with { Inventory = Installations with { Knowledge = catalogue.Knowledge } };
        using var flow = new StorageWizardSession(new Discovery(), new Store(state), upgrade: true);
        using var form = new StorageWatchForm(flow);
        var chooser = Assert.Single(Children(form).OfType<ComboBox>(), c => c.AccessibleName == "Coding agent and model");
        Assert.Equal("Codex CLI (Example Model, High)", chooser.Items[1]?.ToString());
        Assert.Equal(2, chooser.Items.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAgreedModelStaysVisibleUntilConsentIsRevoked(bool checkAgain)
    {
        byte[] deployed = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath));
        var currentCatalogue = CatalogueWithModel("Example Earlier Model", "Max");
        var nextCatalogue = CatalogueWithModel("Example Revised Model", "High");
        var originalInventory = Installations with { Knowledge = currentCatalogue.Knowledge };
        var nextInventory = originalInventory with { Knowledge = nextCatalogue.Knowledge };
        var pending = StorageReview.Consent(ForAgent() with
        {
            Agent = AgentChoice.Codex,
            Inventory = originalInventory
        }, true);
        pending = StorageReview.MarkPreviewed(pending, pending.RequestId);
        string originalPrompt = StorageReview.BuildPrompt(pending);
        Assert.NotEmpty(originalPrompt);
        var resumed = checkAgain
            ? pending with { Step = StorageStep.FindApps }
            : pending with { Inventory = nextInventory };
        var discovery = new Discovery { NextInventory = nextInventory };
        using var flow = new StorageWizardSession(discovery, new Store(resumed), upgrade: true);
        if (checkAgain)
        {
            await flow.CheckAgainAsync();
            Assert.Same(nextCatalogue.Knowledge, flow.State.Inventory!.Knowledge);
            await flow.NextAsync();
            await flow.NextAsync();
        }

        using var form = new StorageWatchForm(flow);
        var chooser = Assert.Single(Children(form).OfType<ComboBox>(), c => c.AccessibleName == "Coding agent and model");
        var consent = Assert.Single(Children(form).OfType<CheckBox>(),
            c => c.AccessibleName == "I have access to the chosen model and agree to use my plan.");
        Assert.Equal("Codex CLI (Example Earlier Model, Max)", chooser.SelectedItem?.ToString());
        Assert.True(consent.Checked);
        Assert.True(flow.CanAdvance);
        Assert.Equal(originalPrompt, flow.PreviewPrompt());
        Assert.True(StorageReview.TryRead(flow.State, Reply(pending.RequestId), out _, out var error), error);

        consent.Checked = false;
        Assert.Equal("Codex CLI (Example Revised Model, High)", chooser.SelectedItem?.ToString());
        Assert.False(consent.Checked);
        Assert.False(flow.CanPreview);
        Assert.False(flow.CanAdvance);

        consent.Checked = true;
        Assert.NotEqual(pending.RequestId, flow.State.RequestId);
        Assert.Equal("Codex CLI (Example Revised Model, High)", chooser.SelectedItem?.ToString());
        Assert.True(flow.CanPreview);
        Assert.False(flow.CanAdvance);

        StorageInstallationCatalogue CatalogueWithModel(string model, string effort)
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(deployed)!;
            var choice = json["agentRecommendations"]!.AsArray().Single(item => (string?)item!["variant"] == "v04")!;
            choice["model"] = model;
            choice["effort"] = effort;
            return Assert.IsType<StorageInstallationCatalogue>(
                StorageInstallationCatalogue.Parse(JsonSerializer.SerializeToUtf8Bytes(json)));
        }
    }

    [Fact]
    public async Task OnlyNextOnTheTwoPreflightsStartsDiscovery()
    {
        var discovery = new Discovery();
        var store = new Store(new StorageBaseline());
        using var opening = new StorageWizardSession(discovery, store, upgrade: true);
        Assert.Equal(StorageStep.Welcome, opening.State.Step);
        Assert.False(opening.Back());
        foreach (var step in new[] { StorageStep.Invitation, StorageStep.Environment })
        {
            await opening.NextAsync();
            Assert.Equal(step, opening.State.Step);
        }
        Assert.Empty(discovery.Calls);

        await opening.NextAsync();
        Assert.Equal(StorageStep.EnvironmentFacts, opening.State.Step);
        Assert.True(opening.Back());
        Assert.Equal(StorageStep.Environment, opening.State.Step);
        Assert.True(opening.SaveForLater());

        using var resumed = new StorageWizardSession(discovery, store, upgrade: true);
        Assert.Equal(StorageStep.Environment, resumed.State.Step);
        Assert.Equal(["environment"], discovery.Calls);
        await resumed.NextAsync();
        Assert.Same(EnvironmentFacts, resumed.State.Environment);
        await resumed.NextAsync();
        Assert.Equal(StorageStep.FindApps, resumed.State.Step);
        Assert.Equal(["environment"], discovery.Calls);
        await resumed.NextAsync();
        Assert.Equal(StorageStep.InstalledApps, resumed.State.Step);
        Assert.Same(Installations, resumed.State.Inventory);
        Assert.Equal(["environment", "installations"], discovery.Calls);
    }

    [Theory]
    [InlineData(StorageStep.Purpose, true)]
    [InlineData(StorageStep.DriveProblem, true)]
    [InlineData(StorageStep.DriveActivity, true)]
    [InlineData(StorageStep.Causes, true)]
    [InlineData(StorageStep.Overview, true)]
    [InlineData(StorageStep.Overview, false)]
    public async Task BackFollowsPersistedRoute(StorageStep origin, bool skip)
    {
        var discovery = new Discovery();
        var store = new Store(new StorageBaseline());
        using (var opening = new StorageWizardSession(discovery, store, upgrade: true))
        {
            Assert.True(opening.OpenDetails());
            while (opening.State.Step < origin) await opening.NextAsync();
            if (skip) opening.SkipToSetup();
            else await opening.NextAsync();
            Assert.Equal(StorageStep.Invitation, opening.State.Step);
            Assert.True(opening.SaveForLater());
        }

        using var resumed = new StorageWizardSession(discovery, store, upgrade: true);
        Assert.True(resumed.Back());
        Assert.Equal(origin, resumed.State.Step);
        while (resumed.Back())
            Assert.True(resumed.State.Step < origin);
        Assert.Equal(StorageStep.Welcome, resumed.State.Step);
        await resumed.NextAsync();
        Assert.True(resumed.Back());
        Assert.Equal(StorageStep.Welcome, resumed.State.Step);
        Assert.Empty(discovery.Calls);
        Assert.Empty(resumed.State.RequestId);
        Assert.False(resumed.State.PlanConfirmed);
    }

    [Fact]
    public async Task LocalResultsReturnToAgentCheckWithoutRestoringConsent()
    {
        var discovery = new Discovery();
        var store = new Store(ForAgent());
        using (var opening = new StorageWizardSession(discovery, store, upgrade: true))
        {
            opening.SelectAgent(AgentChoice.Codex);
            opening.Consent(true);
            Preview(opening);
            opening.ReviewLocally();
            Assert.Equal(StorageStep.Review, opening.State.Step);
            Assert.True(opening.SaveForLater());
        }

        using var resumed = new StorageWizardSession(discovery, store, upgrade: true);
        Assert.True(resumed.Back());
        Assert.Equal(StorageStep.AgentCheck, resumed.State.Step);
        Assert.False(resumed.State.PlanConfirmed);
        Assert.Empty(resumed.State.RequestId);
        Assert.Empty(resumed.PreviewPrompt());
        Assert.Empty(discovery.Calls);
    }

    [Theory]
    [InlineData("Use local results")]
    [InlineData("Clear response")]
    public async Task KeepAnswerIsDefault(string action)
    {
        var store = new Store(ForAgent());
        using var session = new StorageWizardSession(new Discovery(), store, upgrade: true);
        session.SelectAgent(AgentChoice.Codex);
        session.Consent(true);
        Preview(session);
        await session.NextAsync(Reply(session.State.RequestId));
        Assert.True(session.Back());
        var accepted = session.State;
        var questions = new List<string>();
        using var form = new StorageWatchForm(session, confirmDiscard: question =>
        {
            questions.Add(question);
            return false;
        });

        Click(Assert.Single(Children(form), c => c.Text == action));
        Assert.Single(questions);
        Assert.Equal(accepted, session.State);
        Assert.Equal(accepted, store.Value);
    }

    [Theory]
    [InlineData("Back")]
    [InlineData("Save for later")]
    [InlineData("Use local results")]
    public async Task DraftSurvivesCancelledExit(string action)
    {
        using var session = new StorageWizardSession(new Discovery(), new Store(ForAgent()), upgrade: true);
        session.SelectAgent(AgentChoice.Codex);
        session.Consent(true);
        Preview(session);
        int questions = 0;
        using var form = new StorageWatchForm(session, confirmDiscard: _ => { questions++; return false; });
        var editor = Assert.Single(Children(form).OfType<TextBox>(), c => c.AccessibleName == "Agent response");
        editor.Text = "synthetic unsubmitted response";
        var before = session.State;

        Click(Assert.Single(Children(form), c => c.Text == action));
        Assert.Equal(1, questions);
        Assert.Equal(before, session.State);
        Assert.Equal("synthetic unsubmitted response", editor.Text);
    }

    [Fact]
    public async Task OptionalIntroIsReachableAndCanBeSkippedWithoutReadingThePc()
    {
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, new Store(new StorageBaseline()), upgrade: true);
        using var form = new StorageWatchForm(session);

        Click(Assert.Single(Children(form), c => c.Text == "Read more"));
        Assert.Equal(StorageStep.Purpose, session.State.Step);
        foreach (var step in new[] { StorageStep.DriveProblem, StorageStep.DriveActivity, StorageStep.Causes, StorageStep.Overview })
        {
            await session.NextAsync();
            Assert.Equal(step, session.State.Step);
        }
        Click(Assert.Single(Children(form), c => c.Text == "Skip to setup"));
        Assert.Equal(StorageStep.Invitation, session.State.Step);
        Assert.Empty(discovery.Calls);
    }

    [Fact]
    public async Task ClosingDuringAReadResumesAtThePreflight()
    {
        var pending = new TaskCompletionSource<StorageEnvironment>(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new Discovery { PendingEnvironment = pending.Task };
        var store = new Store(new StorageBaseline { Step = StorageStep.Environment });
        using var opening = new StorageWizardSession(discovery, store, upgrade: true);
        var read = opening.NextAsync();
        Assert.True(opening.Busy);
        Assert.False(opening.Back());
        Assert.True(opening.SaveForLater());
        opening.Dispose();
        Assert.True(discovery.Cancellation.IsCancellationRequested);
        pending.SetResult(EnvironmentFacts);
        await read;

        using var resumed = new StorageWizardSession(discovery, store, upgrade: true);
        Assert.Equal(StorageStep.Environment, resumed.State.Step);
        Assert.Null(resumed.State.Environment);
        Assert.Equal(["environment"], discovery.Calls);
    }

    [Fact]
    public async Task CheckingAgainWithWeakerMethodEvidenceClearsTheOldConsent()
    {
        var pending = StorageReview.Consent(ForAgent() with { Agent = AgentChoice.Codex }, true);
        pending = StorageReview.MarkPreviewed(pending, pending.RequestId);
        Assert.NotEmpty(pending.PreviewedRequestId);
        var rows = Installations.Rows.ToArray();
        rows[0] = rows[0] with { Method = "Unknown", Confidence = MethodEvidence.Unknown };
        var discovery = new Discovery { NextInventory = Installations with { Rows = rows } };

        using var flow = new StorageWizardSession(discovery, new Store(pending with { Step = StorageStep.FindApps }), upgrade: true);
        await flow.CheckAgainAsync();

        Assert.Equal(StorageStep.InstalledApps, flow.State.Step);
        Assert.Equal("Unknown", flow.State.Inventory!.Rows[0].Method);
        Assert.Empty(flow.State.RequestId);
        Assert.Empty(flow.State.PreviewedRequestId);
        Assert.False(flow.State.PlanConfirmed);
    }

    [Fact]
    public async Task OnlyAnExplicitCheckAgainCanReplaceCachedInstallations()
    {
        var discovery = new Discovery();
        var store = new Store(ForAgent() with { Step = StorageStep.FindApps });
        using var flow = new StorageWizardSession(discovery, store, upgrade: true);
        await flow.NextAsync();
        Assert.Equal(StorageStep.InstalledApps, flow.State.Step);
        Assert.Empty(discovery.Calls);
        Assert.True(flow.Back());
        await flow.CheckAgainAsync();
        Assert.Equal(StorageStep.InstalledApps, flow.State.Step);
        Assert.Equal(ToolUse.InUse, flow.State.Usage["v04"]);

        Assert.True(flow.Back());
        discovery.NextInventory = new InstallationInventory([], Partial: true);
        await flow.CheckAgainAsync();
        Assert.Equal(StorageStep.FindApps, flow.State.Step);
        Assert.Same(Installations, flow.State.Inventory);
        Assert.Equal(ToolUse.InUse, flow.State.Usage["v04"]);

        discovery.NextInventory = Installations with { Rows = [Installations.Rows[1]], Partial = false };
        await flow.CheckAgainAsync();
        Assert.Equal(StorageStep.InstalledApps, flow.State.Step);
        Assert.Single(flow.State.Inventory!.Rows);
        Assert.Empty(flow.State.Usage);
    }

    [Fact]
    public async Task AUserWithoutAnEligibleAgentCanSaveAndConfirmTheLocalReview()
    {
        var discovery = new Discovery();
        var store = new Store(At(StorageStep.CurrentUse));
        using var first = new StorageWizardSession(discovery, store, upgrade: false);
        Assert.Empty(first.State.Usage);
        first.SetUse("v05", ToolUse.InUse);
        await first.NextAsync();
        Assert.Equal(StorageStep.Review, first.State.Step);
        Assert.False(first.CanPreview);
        Assert.False(first.CanOpenAgentReview);
        Assert.True(first.CanAdvance);
        Assert.True(first.SaveForLater());

        using var resumed = new StorageWizardSession(discovery, store, upgrade: false);
        Assert.Equal(StorageStep.Review, resumed.State.Step);
        Assert.Equal(ToolUse.InUse, resumed.State.Usage["v05"]);
        Assert.True(resumed.State.Inventory!.Partial);
        Assert.Equal(2, resumed.State.Inventory.Rows.Length);
        Assert.Null(resumed.State.ConfirmedUtc);
        await resumed.NextAsync();
        Assert.Equal(StorageStep.Confirmed, store.Value.Step);
        Assert.False(store.Value.PlanConfirmed);
        Assert.Empty(store.Value.Findings);
        Assert.Empty(discovery.Calls);
    }

    [Fact]
    public async Task EmptyInventoryGoesStraightToLocalReview()
    {
        var empty = At(StorageStep.InstalledApps) with { Inventory = Installations with { Rows = [] } };
        var store = new Store(empty);
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, store, upgrade: true);

        await session.NextAsync();
        Assert.Equal(StorageStep.Review, session.State.Step);
        Assert.True(session.Back());
        Assert.Equal(StorageStep.InstalledApps, session.State.Step);
        await session.NextAsync();
        await session.NextAsync();

        Assert.Equal(StorageStep.Confirmed, store.Value.Step);
        Assert.Empty(store.Value.Inventory!.Rows);
        Assert.Empty(discovery.Calls);
    }

    [Fact]
    public async Task SkippingAnAgentReviewWithAnAcceptedResponseClearsTheGrant()
    {
        var store = new Store(ForAgent());
        using var session = new StorageWizardSession(new Discovery(), store, upgrade: true);
        session.SelectAgent(AgentChoice.Codex);
        session.Consent(true);
        Preview(session);
        string reply = Reply(session.State.RequestId);
        await session.NextAsync(reply);
        Assert.True(session.Back());
        Assert.NotEmpty(session.State.Findings);

        using var form = new StorageWatchForm(session);
        Click(Assert.Single(Children(form), c => c.Text == "Use local results"));

        Assert.Equal(StorageStep.Review, store.Value.Step);
        Assert.Equal(AgentChoice.None, store.Value.Agent);
        Assert.False(store.Value.PlanConfirmed);
        Assert.Empty(store.Value.RequestId);
        Assert.Empty(store.Value.RequestFingerprint);
        Assert.Empty(store.Value.PreviewedRequestId);
        Assert.Null(store.Value.ReviewGrant);
        Assert.Empty(store.Value.Findings);
        Assert.Same(Installations, store.Value.Inventory);
        Assert.False(StorageReview.TryRead(session.State, reply, out _, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GoingBackToInstalledAppsPreservesPendingAndAcceptedAgentReviews(bool accepted)
    {
        var store = new Store(ForAgent());
        using var session = new StorageWizardSession(new Discovery(), store, upgrade: true);
        session.SelectAgent(AgentChoice.Codex);
        session.Consent(true);
        Preview(session);
        string reply = Reply(session.State.RequestId);
        if (accepted)
        {
            await session.NextAsync(reply);
            Assert.Equal(StorageStep.Review, session.State.Step);
            Assert.True(session.Back());
        }
        var agentReview = session.State;

        Assert.True(session.Back());
        Assert.True(session.Back());
        Assert.Equal(StorageStep.InstalledApps, session.State.Step);
        using var form = new StorageWatchForm(session);
        Assert.DoesNotContain(Children(form), control => control.Text == "Review results");

        session.ReviewLocally();
        Assert.Equal(agentReview with { Step = StorageStep.InstalledApps }, store.Value);

        await session.NextAsync();
        Assert.Equal(StorageStep.CurrentUse, session.State.Step);
        await session.NextAsync();
        Assert.Equal(agentReview, session.State);
        await session.NextAsync(accepted ? "" : reply);
        Assert.Equal(StorageStep.Review, session.State.Step);
        Assert.Equal(agentReview.PreviewedRequestId, session.State.PreviewedRequestId);
        Assert.Equal(2, session.State.Findings.Length);
    }

    [Fact]
    public async Task EveryInstallationMustBeValidatedAndReviewedBeforeConfirmation()
    {
        var store = new Store(ForAgent());
        using var flow = new StorageWizardSession(new Discovery(), store, upgrade: true, () => ConfirmedUtc);
        flow.SelectAgent(AgentChoice.Codex);
        Assert.False(flow.CanPreview);
        flow.Consent(true);
        Assert.True(flow.CanPreview);

        string requestId = flow.State.RequestId;
        string reply = Reply(requestId);
        await flow.NextAsync(reply);
        Assert.Equal(StorageStep.AgentCheck, flow.State.Step);
        Assert.Empty(flow.State.Findings);

        string prompt = Preview(flow);
        Assert.Contains(requestId, prompt, StringComparison.Ordinal);
        Assert.Contains("i001", prompt, StringComparison.Ordinal);
        Assert.Contains("i002", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Q:", prompt, StringComparison.Ordinal);
        Assert.True(flow.Back());
        Assert.Equal(StorageStep.CurrentUse, flow.State.Step);
        await flow.NextAsync();
        Assert.Equal(StorageStep.AgentCheck, flow.State.Step);
        Assert.Equal(requestId, flow.State.PreviewedRequestId);
        Assert.Equal(prompt, flow.PreviewPrompt());
        await flow.NextAsync(Reply(requestId, omitInactive: true));
        Assert.Equal(StorageStep.AgentCheck, flow.State.Step);
        Assert.NotEmpty(flow.Error);
        await flow.NextAsync(reply);
        Assert.Equal(StorageStep.Review, flow.State.Step);
        Assert.Null(store.Value.ConfirmedUtc);

        Assert.True(flow.Back());
        Assert.Equal(StorageStep.AgentCheck, flow.State.Step);
        Assert.Equal(2, flow.State.Findings.Length);
        await flow.NextAsync();
        Assert.Equal(StorageStep.Review, flow.State.Step);
        await flow.NextAsync();

        Assert.Equal(StorageStep.Confirmed, flow.State.Step);
        Assert.Equal(ConfirmedUtc, store.Value.ConfirmedUtc);
        Assert.Equal("Unknown", store.Value.Findings.Single(f => f.Id == "i002").Method);
        Assert.False(flow.Back());
    }

    [Fact]
    public async Task EditingUsageRevokesConsentAndRejectsTheEarlierReply()
    {
        using var flow = new StorageWizardSession(new Discovery(), new Store(ForAgent()), upgrade: true);
        flow.SelectAgent(AgentChoice.Codex);
        flow.Consent(true);
        var old = flow.State.RequestId;
        Preview(flow);
        Assert.True(flow.Back());
        flow.SetUse("v04", ToolUse.Unsure);
        await flow.NextAsync();
        Assert.Equal(StorageStep.Review, flow.State.Step);
        Assert.False(flow.CanPreview);
        Assert.False(flow.State.PlanConfirmed);
        Assert.Empty(flow.State.RequestId);
        Assert.Empty(flow.State.PreviewedRequestId);

        Assert.True(flow.Back());
        flow.SetUse("v04", ToolUse.InUse);
        Assert.True(flow.OpenAgentReview());
        flow.SelectAgent(AgentChoice.Codex);
        flow.Consent(true);
        Assert.NotEqual(old, flow.State.RequestId);
        Preview(flow);
        await flow.NextAsync(Reply(old));
        Assert.Equal(StorageStep.AgentCheck, flow.State.Step);
        Assert.Empty(flow.State.Findings);
    }

    [Fact]
    public async Task ReopeningTheAgentStepEnablesTheOriginalReplyInTheForm()
    {
        var store = new Store(ForAgent());
        var discovery = new Discovery();
        string id;
        using (var opening = new StorageWizardSession(discovery, store, upgrade: true))
        {
            opening.SelectAgent(AgentChoice.Codex);
            opening.Consent(true);
            id = opening.State.RequestId;
            using var openingForm = new StorageWatchForm(opening);
            using var preview = openingForm.PreviewWindow();
            Assert.NotNull(preview);
            var request = Assert.Single(Children(preview).OfType<TextBox>());
            Assert.Contains(id, request.Text, StringComparison.Ordinal);
            Assert.False(opening.CanAdvance);

            // Exercise the real event subscription while keeping the preview off the desktop.
            typeof(Form).GetMethod("OnShown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(preview, [EventArgs.Empty]);
            Assert.True(opening.CanAdvance);
            Assert.True(opening.SaveForLater());
        }

        using var reopened = new StorageWizardSession(discovery, store, upgrade: true);
        using var form = new StorageWatchForm(reopened);
        var reply = Assert.Single(Children(form).OfType<TextBox>(), control => control.AccessibleName == "Agent response");
        Assert.True(reply.Enabled);
        Assert.Contains(Children(form), control => control.Text.Contains("Paste the original answer here", StringComparison.Ordinal));
        Assert.Equal(id, reopened.State.RequestId);
        await reopened.NextAsync(Reply(id));

        Assert.Equal(StorageStep.Review, reopened.State.Step);
        Assert.Empty(discovery.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedSaveDoesNotConfirmAndTheReviewCanBeRetried(bool agentReview)
    {
        var store = new Store(agentReview ? ForAgent() : At(StorageStep.CurrentUse));
        using (var first = new StorageWizardSession(new Discovery(), store, upgrade: true))
        {
            if (agentReview)
            {
                first.SelectAgent(AgentChoice.Codex);
                first.Consent(true);
                Preview(first);
                await first.NextAsync(Reply(first.State.RequestId));
            }
            else await first.NextAsync();
            Assert.True(first.SaveForLater());
        }

        var discovery = new Discovery();
        using var resumed = new StorageWizardSession(discovery, store, upgrade: true, () => ConfirmedUtc);
        Assert.Equal(StorageStep.Review, resumed.State.Step);
        store.AllowSave = false;
        await resumed.NextAsync();
        Assert.Equal(StorageStep.Review, resumed.State.Step);
        Assert.Null(resumed.State.ConfirmedUtc);
        Assert.NotEmpty(resumed.Error);

        store.AllowSave = true;
        await resumed.NextAsync();
        Assert.Equal(ConfirmedUtc, store.Value.ConfirmedUtc);
        Assert.Empty(discovery.Calls);
    }

    [Fact]
    public void HeldEnterIsSwallowedBeforeItCanStartARead()
    {
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, new Store(new StorageBaseline { Step = StorageStep.Environment }), upgrade: true);
        using var form = new StorageWatchForm(session);
        Assert.Same(TrayIcons.App, form.Icon);
        var next = Assert.IsAssignableFrom<Button>(form.AcceptButton);
        var processCmdKey = typeof(Form).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        const long fresh = 1, repeat = 1 | 1L << 30;
        bool Swallowed(Keys keys, long flags) => (bool)processCmdKey.Invoke(form,
            [Message.Create(next.Handle, 0x100, (nint)(keys & Keys.KeyCode), (nint)flags), keys])!;

        Assert.False(Swallowed(Keys.Enter, fresh));
        Assert.True(Swallowed(Keys.Enter, repeat));
        Assert.True(Swallowed(Keys.Shift | Keys.Enter, repeat));
        Assert.False(Swallowed(Keys.Down, repeat));
        Assert.Equal(StorageStep.Environment, session.State.Step);
        Assert.Empty(discovery.Calls);
    }

    [Fact]
    public async Task EscapeClosesStorageWatchAndRetriesSavingProgress()
    {
        var store = new Store(new StorageBaseline()) { AllowSave = false };
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, store, upgrade: true);
        using var form = new StorageWatchForm(session);
        _ = form.Handle;
        bool closed = false;
        form.FormClosed += (_, _) => closed = true;
        var processDialogKey = typeof(Form).GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic)!;

        await session.NextAsync();
        Assert.Equal(StorageStep.Invitation, session.State.Step);
        Assert.Equal(StorageStep.Welcome, store.Value.Step);
        store.AllowSave = true;
        Assert.Equal(true, processDialogKey.Invoke(form, [Keys.Escape]));

        Assert.True(closed);
        Assert.Equal(StorageStep.Invitation, store.Value.Step);
        Assert.Empty(discovery.Calls);
    }

    [Fact]
    public async Task ExistingDateEvidenceRemainsVisibleWhenTheAgentReturnsUnknown()
    {
        using var session = new StorageWizardSession(new Discovery(), new Store(ForAgent()), upgrade: true);
        session.SelectAgent(AgentChoice.Codex);
        session.Consent(true);
        Preview(session);
        await session.NextAsync(Reply(session.State.RequestId));
        Assert.Equal(StorageStep.Review, session.State.Step);

        using var form = new StorageWatchForm(session);
        var table = Assert.Single(Children(form).OfType<StorageTable>(), c => c.AccessibleName == "Dated installation evidence");
        var rows = table.Rows.Cast<DataGridViewRow>().ToArray();
        Assert.Equal(["2 Mar 2025", "3 Apr 2025", "Undated"], rows.Select(r => Assert.IsType<string>(r.Cells[0].Value)));
        Assert.Equal("Windows package record", rows[1].Cells[2].Value);
        Assert.Equal("Unknown", rows[0].Cells[3].Value);
    }

    [Fact]
    public async Task LocalReviewShowsEveryDatedClueBeforeItCanBeSaved()
    {
        var store = new Store(new StorageBaseline { Step = StorageStep.FindApps, Environment = EnvironmentFacts });
        using var session = new StorageWizardSession(new Discovery(), store, upgrade: true);
        using var form = new StorageWatchForm(session);

        await session.NextAsync();
        Assert.Equal(StorageStep.InstalledApps, session.State.Step);
        Click(Assert.Single(Children(form), c => c.Text == "Review results"));
        Assert.Equal(StorageStep.Review, session.State.Step);
        Assert.Null(store.Value.ConfirmedUtc);
        var table = Assert.Single(Children(form).OfType<StorageTable>(), c => c.AccessibleName == "Dated installation evidence");
        var rows = table.Rows.Cast<DataGridViewRow>().ToArray();
        Assert.Equal(["2 Mar 2025", "3 Apr 2025", "Undated"], rows.Select(r => Assert.IsType<string>(r.Cells[0].Value)));
        Assert.Equal("File creation timestamp", rows[0].Cells[2].Value);
        Assert.Equal("Windows package record", rows[1].Cells[2].Value);
        Assert.Equal(3, table.Columns.Count);

        await session.NextAsync();
        Assert.Equal(StorageStep.Confirmed, store.Value.Step);
        Assert.Empty(store.Value.Findings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadableProgressShowsOnlyAvailableRecoveryActions(bool canStartAgain)
    {
        var store = new Store(new StorageBaseline())
        {
            LoadFailed = true, AllowSave = false, CanStartAgain = canStartAgain,
        };
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, store, upgrade: false);
        using var form = new StorageWatchForm(session);
        Assert.Contains(Children(form), c => c.Text.Contains("Close and reopen Storage Watch to retry", StringComparison.Ordinal));
        var buttons = Children(form).OfType<Button>().Where(WindowFitTests.OwnVisible).Select(c => c.Text);
        string[] expected = canStartAgain ? ["Close", "Start again"] : ["Close"];
        Assert.Equal(expected, buttons.Order(StringComparer.Ordinal));
        Assert.Equal(canStartAgain, session.CanStartAgain);
        Assert.False(session.OpenDetails());
        await session.NextAsync();
        Assert.Equal(StorageStep.Welcome, session.State.Step);
        Assert.Equal(StorageStep.Welcome, store.Value.Step);
        Assert.True(session.SaveForLater());
        Assert.Empty(discovery.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartingAgainRequiresConfirmationAndKeepsTheOldStateWhenItFails(bool unreadable)
    {
        var original = At(StorageStep.Confirmed) with { ConfirmedUtc = ConfirmedUtc };
        var store = new Store(original) { LoadFailed = unreadable };
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, store, upgrade: true);
        bool confirm = false;
        using var form = new StorageWatchForm(session, confirmStartAgain: () => confirm);
        var initial = session.State;
        var startAgain = Assert.Single(Children(form).OfType<Button>(), c => c.Text == "Start again");

        Click(startAgain);
        Assert.Equal(0, store.RestartAttempts);
        Assert.Same(initial, session.State);

        confirm = true;
        Click(startAgain);
        Assert.Equal(1, store.RestartAttempts);
        Assert.Same(initial, session.State);
        Assert.Same(original, store.Value);
        Assert.NotEmpty(session.Error);

        store.AllowRestart = true;
        Click(startAgain);
        Assert.Equal(2, store.RestartAttempts);
        Assert.Equal(StorageStep.Invitation, session.State.Step);
        Assert.Equal(StorageStep.Welcome, store.Value.Step);
        Assert.Null(store.Value.ConfirmedUtc);
        Assert.Null(session.State.Inventory);
        Assert.Empty(session.Error);
        store.AllowSave = false;
        Assert.False(session.SaveForLater());
        Assert.Equal(StorageStep.Invitation, session.State.Step);
        Assert.Equal(StorageStep.Welcome, store.Value.Step);
        store.AllowSave = true;
        Assert.True(session.SaveForLater());
        Assert.Equal(StorageStep.Invitation, store.Value.Step);
        Assert.Empty(discovery.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadableProgressCanCheckForKnowledgeUpdatesWithoutRestarting(bool canStartAgain)
    {
        var original = At(StorageStep.Confirmed) with { ConfirmedUtc = ConfirmedUtc };
        var store = new Store(original) { LoadFailed = true, CanStartAgain = canStartAgain };
        var updates = new KnowledgeUpdate();
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, store, upgrade: true);
        using var form = new StorageWatchForm(session, text: 1.5f, updates: updates);
        form.FitTo(new Rectangle(0, 0, 1024, 552));
        var buttons = Children(form).OfType<Button>().Where(WindowFitTests.OwnVisible).Select(control => control.Text);
        string[] expected = canStartAgain ? ["Check for knowledge updates", "Close", "Start again"] : ["Check for knowledge updates", "Close"];
        Assert.Equal(expected, buttons.Order(StringComparer.Ordinal));
        Assert.Equal(0, updates.Checks);

        await CheckKnowledge(form);

        Assert.Equal(1, updates.Checks);
        Assert.Contains(Children(form).Where(WindowFitTests.OwnVisible), control =>
            control.Text.Contains("Close and reopen Storage Watch to retry your saved setup", StringComparison.Ordinal));
        Assert.True(session.LoadFailed);
        Assert.False(session.CanAdvance);
        Assert.Equal(1, store.LoadAttempts);
        Assert.Equal(0, store.RestartAttempts);
        Assert.Same(original, store.Value);
        Assert.Empty(discovery.Calls);
        Assert.Empty(form.LayoutProblems(WindowFitTests.OwnVisible));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnverifiedWindowsAccountCanOnlyCloseWithoutOpeningSetupData(bool loadFailed)
    {
        var store = new Store(At(StorageStep.Confirmed) with { ConfirmedUtc = ConfirmedUtc })
        {
            AccountUnavailable = true, LoadFailed = loadFailed,
        };
        var updates = new KnowledgeUpdate();
        var discovery = new Discovery();
        using var session = new StorageWizardSession(discovery, store, upgrade: true);
        using var form = new StorageWatchForm(session, updates: updates);

        var visibleButtons = Children(form).OfType<Button>().Where(WindowFitTests.OwnVisible);
        Assert.Equal("Close", Assert.Single(visibleButtons).Text);
        Assert.Contains(Children(form), c => c.Text.Contains("same Windows account", StringComparison.Ordinal));
        Assert.False(session.CanAdvance);
        Assert.False(session.CanStartAgain);
        Assert.True(session.SaveForLater());
        await session.NextAsync();
        await CheckKnowledge(form);
        Assert.Equal(0, updates.Checks);
        Assert.Equal(0, store.LoadAttempts);
        Assert.Empty(discovery.Calls);
    }

    [Fact]
    public void EnvironmentShowsLinuxDistributionAndTypeWithoutAnUnknownFileSystemColumn()
    {
        using var session = new StorageWizardSession(new Discovery(), new Store(At(StorageStep.EnvironmentFacts)), upgrade: true);
        using var form = new StorageWatchForm(session);
        var table = Assert.Single(Children(form).OfType<StorageTable>(), c => c.AccessibleName == "Linux on Windows");
        Assert.Equal(["Distribution", "Type"], table.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText));
        var row = Assert.Single(table.Rows.Cast<DataGridViewRow>());
        Assert.Equal("Example Linux", row.Cells[0].Value);
        Assert.Equal("WSL 2", row.Cells[1].Value);
    }

    [Theory]
    [InlineData(1f, 900, 630)]
    [InlineData(1.5f, 1024, 552)]
    public void AOneCopyTimelineFitsItsWrappedHeaderAndRow(float textScale, int width, int height)
    {
        var single = Installations.Rows[1] with { Evidence = [new("WindowsPackage", null), new("PackageDate", new DateOnly(2025, 4, 3))] };
        var snapshot = At(StorageStep.Review) with
        {
            Inventory = Installations with { Rows = [single], Partial = false },
        };
        using var session = new StorageWizardSession(new Discovery(), new Store(snapshot), upgrade: true);
        using var form = new StorageWatchForm(session, textScale);
        form.FitTo(new Rectangle(0, 0, width, height));
        var table = Assert.Single(Children(form).OfType<StorageTable>(), c => c.AccessibleName == "Dated installation evidence");
        var row = Assert.Single(table.Rows.Cast<DataGridViewRow>());
        Assert.True(table.Height >= table.ColumnHeadersHeight + row.Height + 2);
        Assert.Empty(form.LayoutProblems(WindowFitTests.OwnVisible));
    }

    [Theory]
    [InlineData(StorageStep.Invitation)]
    [InlineData(StorageStep.Confirmed)]
    public void KnowledgeUpdateControlIsAvailableWithoutStartingAReadOrConnection(StorageStep step)
    {
        string root = Path.Combine(Path.GetTempPath(), "pw-storage-update-form-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root, outDir: null, secure: false);
            int handlersCreated = 0;
            var updates = new StorageCatalogueUpdates(paths, () =>
            {
                handlersCreated++;
                throw new InvalidOperationException("Unexpected HTTP activity.");
            }, _ => true);
            var discovery = new Discovery();
            var state = At(step) with { ConfirmedUtc = step == StorageStep.Confirmed ? ConfirmedUtc : null };
            using var flow = new StorageWizardSession(discovery, new Store(state), upgrade: true);
            using var form = new StorageWatchForm(flow, text: 1.5f, updates: updates, knowledgeRevision: "2037-03-15.2");
            form.FitTo(new Rectangle(0, 0, 1024, 552));

            var controls = Children(form).Where(WindowFitTests.OwnVisible).ToArray();
            var check = Assert.Single(controls.OfType<Button>(), c => c.Text == "Check for knowledge updates");
            Assert.Contains("GitHub", check.AccessibleDescription, StringComparison.Ordinal);
            Assert.Contains(controls, c => c.Text == "Knowledge 2037-03-15.2");
            Assert.Equal(0, handlersCreated);
            Assert.Empty(discovery.Calls);
            Assert.Empty(form.LayoutProblems(WindowFitTests.OwnVisible));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(1f, 900, 630)]
    [InlineData(1.5f, 1024, 552)]
    public async Task NativePagesFitWithNoSidewaysScrolling(float textScale, int width, int height)
    {
        var store = new Store(ForAgent() with { Step = StorageStep.Welcome });
        using var session = new StorageWizardSession(new Discovery(), store, upgrade: true);
        using var form = new StorageWatchForm(session, textScale);
        var area = new Rectangle(0, 0, width, height);
        var initial = form.Size;
        var initialClient = form.ClientSize;
        form.FitTo(area);
        Assert.True(area.Contains(form.Bounds),
            $"At {textScale:P0}, the fitted window {form.Bounds} (client {form.ClientSize}) is outside {area}. " +
            $"The initial size was {initial} (client {initialClient}).");

        foreach (var step in Enum.GetValues<StorageStep>())
        {
            Assert.Equal(step, session.State.Step);
            Assert.Empty(form.LayoutProblems(WindowFitTests.OwnVisible));
            switch (step)
            {
                case StorageStep.Welcome:
                    Assert.True(session.OpenDetails());
                    break;
                case StorageStep.CurrentUse:
                    Assert.True(session.OpenAgentReview());
                    break;
                case StorageStep.AgentCheck:
                    session.SelectAgent(AgentChoice.Codex);
                    session.Consent(true);
                    Assert.Empty(form.LayoutProblems(WindowFitTests.OwnVisible));
                    Preview(session);
                    await session.NextAsync(Reply(session.State.RequestId));
                    break;
                case StorageStep.Confirmed:
                    break;
                default:
                    await session.NextAsync();
                    break;
            }
        }
    }

    [Theory]
    [InlineData(true, "PoolWatch is now AI Dev Companion")]
    [InlineData(false, "Welcome to AI Dev Companion")]
    public void WelcomeMatchesTheEntryAndNextIsWired(bool upgrade, string title)
    {
        var store = new Store(new StorageBaseline());
        using var session = new StorageWizardSession(new Discovery(), store, upgrade);
        using var form = new StorageWatchForm(session);
        var all = Children(form).ToArray();
        Assert.Contains(all, c => c.AccessibleName == title);
        Click(Assert.Single(all, c => c is Button && c.Text == "Set up"));
        Assert.Equal(StorageStep.Invitation, session.State.Step);
    }

    [Theory]
    [InlineData(48, false)]
    [InlineData(62, false)]
    [InlineData(93, false)]
    [InlineData(72, true)]
    public void WelcomeMarksKeepTheirArtworkAndDetailWhenScaled(int extent, bool previous)
    {
        string resource = previous ? "poolwatch-emblem.png" : "poolwatch.ico";
        using var artwork = typeof(StorageAppMark).Assembly.GetManifestResourceStream(resource)!;
        using var data = new MemoryStream();
        artwork.CopyTo(data);
        byte[] bytes = data.ToArray();
        // The only PNG in the app icon is its large frame. Find it independently of the icon directory reader.
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        int pngStart = bytes.AsSpan().IndexOf(signature);
        Assert.True(pngStart >= 0, $"{resource} has no PNG artwork.");
        using var png = new MemoryStream(bytes, pngStart, bytes.Length - pngStart, writable: false);
        using var source = Image.FromStream(png);
        if (!previous) Assert.Equal(new Size(256, 256), source.Size);

        Color background = Color.FromArgb(238, 243, 235);
        using var mark = new StorageAppMark(extent, previous) { BackColor = background, Size = new Size(extent + 12, extent) };
        var target = new Rectangle(6, 0, extent, extent);
        using var expected = new Bitmap(mark.Width, mark.Height);
        using (var graphics = Graphics.FromImage(expected))
        {
            graphics.Clear(background);
            graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(source, target);
        }
        using var stretchedIcon = new Bitmap(mark.Width, mark.Height);
        using (var graphics = Graphics.FromImage(stretchedIcon))
        {
            graphics.Clear(background);
            graphics.DrawIcon(TrayIcons.App, target);
        }
        using var actual = new Bitmap(mark.Width, mark.Height);
        mark.DrawToBitmap(actual, mark.ClientRectangle);

        long renderedError = PixelError(expected, actual);
        long stretchedError = PixelError(expected, stretchedIcon);
        Assert.True(renderedError < stretchedError * 0.9,
            $"At {extent}px, the painted {resource} differs from the large artwork by {renderedError}, versus {stretchedError} for the stretched window icon.");
    }

    private static long PixelError(Bitmap expected, Bitmap actual)
    {
        long distance = 0;
        for (int y = 0; y < expected.Height; y++)
        for (int x = 0; x < expected.Width; x++)
        {
            var a = expected.GetPixel(x, y);
            var b = actual.GetPixel(x, y);
            distance += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        }
        return distance;
    }

    private static void Click(Control control) =>
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, [EventArgs.Empty]);

    private static Task CheckKnowledge(StorageWatchForm form) => (Task)typeof(StorageWatchForm)
        .GetMethod("CheckKnowledge", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null)!;

    private static IEnumerable<Control> Children(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    private static StorageBaseline At(StorageStep step) =>
        new() { Step = step, Environment = EnvironmentFacts, Inventory = Installations };

    private static StorageBaseline ForAgent() => At(StorageStep.AgentCheck) with
    {
        Usage = new Dictionary<string, ToolUse> { ["v04"] = ToolUse.InUse, ["v05"] = ToolUse.NotInUse },
    };

    private static string Preview(StorageWizardSession session)
    {
        string prompt = session.PreviewPrompt();
        Assert.NotEmpty(prompt);
        session.RequestPreviewShown(session.State.RequestId);
        return prompt;
    }

    private static string Reply(string requestId, bool omitInactive = false)
    {
        var active = new { id = "i001", method = "npm", date = (string?)null, basis = "GlobalPackage", gap = "Date" };
        var inactive = new { id = "i002", method = "Unknown", date = (string?)null, basis = "None", gap = "MethodAndDate" };
        return JsonSerializer.Serialize(new { requestId, findings = omitInactive ? [active] : new[] { active, inactive } });
    }

    private sealed class Discovery : IStorageDiscovery
    {
        public readonly List<string> Calls = [];
        public Task<StorageEnvironment>? PendingEnvironment;
        public InstallationInventory NextInventory = Installations;
        public CancellationToken Cancellation;

        public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token)
        {
            Calls.Add("environment");
            Cancellation = token;
            return PendingEnvironment ?? Task.FromResult(EnvironmentFacts);
        }

        public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token)
        {
            Calls.Add("installations");
            return Task.FromResult(NextInventory);
        }
    }

    private sealed class KnowledgeUpdate : IStorageCatalogueUpdates
    {
        public int Checks { get; private set; }

        public Task<StorageCatalogueUpdateResult> CheckAsync(CancellationToken stop)
        {
            Checks++;
            return Task.FromResult(new StorageCatalogueUpdateResult(StorageCatalogueUpdateOutcome.Installed, "2037-03-15.3"));
        }
    }

    private sealed class Store(StorageBaseline initial) : IStorageStore
    {
        public StorageBaseline Value { get; private set; } = initial;
        public bool LoadFailed { get; set; }
        public bool AccountUnavailable { get; init; }
        public bool CanStartAgain { get; init; } = true;
        public bool AllowSave { get; set; } = true;
        public bool AllowRestart { get; set; }
        public int LoadAttempts { get; private set; }
        public int RestartAttempts { get; private set; }

        public StorageBaseline Load()
        {
            LoadAttempts++;
            return LoadFailed ? new StorageBaseline() : Value;
        }

        public bool Save(StorageBaseline state)
        {
            if (!AllowSave || LoadFailed || AccountUnavailable || !StorageReview.IsValid(state)) return false;
            Value = state;
            return true;
        }

        public bool TryStartAgain()
        {
            RestartAttempts++;
            if (!CanStartAgain || !AllowRestart || AccountUnavailable) return false;
            Value = new StorageBaseline();
            LoadFailed = false;
            return true;
        }
    }
}
