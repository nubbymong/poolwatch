using System.Reflection;
using System.Text.Json;
using PoolWatch.Core.Storage;
using PoolWatch.Engine;
using PoolWatch.Engine.Storage;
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
        foreach (var step in new[] { StorageStep.Purpose, StorageStep.Memory, StorageStep.Drives,
            StorageStep.Causes, StorageStep.Overview, StorageStep.Invitation, StorageStep.Environment })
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
    public async Task OptionalUsageAllowsDeferWithThePartialFacts()
    {
        var discovery = new Discovery();
        var store = new Store(At(StorageStep.CurrentUse));
        using var first = new StorageWizardSession(discovery, store, upgrade: false);
        Assert.Empty(first.State.Usage);
        first.SetUse("v05", ToolUse.InUse);
        await first.NextAsync();
        first.SelectAgent(AgentChoice.Codex);
        first.Consent(true);
        Assert.False(first.CanPreview);
        Assert.False(first.CanAdvance);
        Assert.True(first.SaveForLater());

        using var resumed = new StorageWizardSession(discovery, store, upgrade: false);
        Assert.Equal(StorageStep.AgentCheck, resumed.State.Step);
        Assert.Equal(ToolUse.InUse, resumed.State.Usage["v05"]);
        Assert.True(resumed.State.Inventory!.Partial);
        Assert.Equal(2, resumed.State.Inventory.Rows.Length);
        Assert.Null(resumed.State.ConfirmedUtc);
        Assert.Empty(discovery.Calls);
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
        Assert.False(flow.CanPreview);
        Assert.False(flow.State.PlanConfirmed);
        Assert.Empty(flow.State.RequestId);
        Assert.Empty(flow.State.PreviewedRequestId);

        Assert.True(flow.Back());
        flow.SetUse("v04", ToolUse.InUse);
        await flow.NextAsync();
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

    [Fact]
    public async Task AFailedSaveDoesNotConfirmAndTheReviewCanBeRetried()
    {
        var store = new Store(ForAgent());
        using (var first = new StorageWizardSession(new Discovery(), store, upgrade: true))
        {
            first.SelectAgent(AgentChoice.Codex);
            first.Consent(true);
            Preview(first);
            await first.NextAsync(Reply(first.State.RequestId));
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
    public async Task UnreadableProgressIsKeptAndTheUserCanStillSeeTheCurrentPage()
    {
        var store = new Store(new StorageBaseline()) { LoadFailed = true, AllowSave = false };
        using var session = new StorageWizardSession(new Discovery(), store, upgrade: false);
        Assert.Contains("Close Storage Watch and reopen it to try again.", session.Error, StringComparison.Ordinal);
        await session.NextAsync();
        Assert.Equal(StorageStep.Purpose, session.State.Step);
        Assert.Equal(StorageStep.Welcome, store.Value.Step);
        Assert.False(session.SaveForLater());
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
            Findings = [new AgentFinding(single.Id, "Unknown", new DateOnly(2025, 4, 3), "PackageDate", "Method")],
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
            using var flow = new StorageWizardSession(discovery, new Store(At(step)), upgrade: true);
            using var form = new StorageWatchForm(flow, text: 1.5f, updates: updates, knowledgeRevision: "2037-03-15.2");
            form.FitTo(new Rectangle(0, 0, 1024, 552));

            var controls = Children(form).Where(WindowFitTests.OwnVisible).ToArray();
            Assert.Single(controls.OfType<Button>(), c => c.Text == "Check for knowledge updates");
            Assert.Contains(controls, c => c.Text.Contains("Future checks use knowledge 2037-03-15.2.", StringComparison.Ordinal) &&
                c.Text.Contains("Only knowledge updates contact GitHub", StringComparison.Ordinal) &&
                c.Text.Contains("send no PC data", StringComparison.Ordinal));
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
        form.FitTo(new Rectangle(0, 0, width, height));

        foreach (var step in Enum.GetValues<StorageStep>())
        {
            Assert.Equal(step, session.State.Step);
            Assert.Empty(form.LayoutProblems(WindowFitTests.OwnVisible));
            switch (step)
            {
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
        var next = Assert.Single(all, c => c is Button && c.Text == "Next");
        typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(next, [EventArgs.Empty]);
        Assert.Equal(StorageStep.Purpose, session.State.Step);
    }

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

    private sealed class Store(StorageBaseline initial) : IStorageStore
    {
        public StorageBaseline Value { get; private set; } = initial;
        public bool LoadFailed { get; init; }
        public bool AllowSave { get; set; } = true;

        public StorageBaseline Load() => Value;

        public bool Save(StorageBaseline state)
        {
            if (!AllowSave) return false;
            Value = state;
            return true;
        }
    }
}
