using System.Text;
using System.Text.Json.Nodes;
using PoolWatch.Core.Storage;
using PoolWatch.Engine;
using PoolWatch.Engine.Storage;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.AppTests;

public sealed class StorageStoreTests : IDisposable
{
    private const string Account = "Example Storage Account";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-storage-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly StorageStore _store;

    public StorageStoreTests()
    {
        _paths = new AppPaths(Path.Combine(_root, "data"), outDir: null, secure: false);
        _store = new StorageStore(_paths, Account, TestCatalogue);
    }

    private string BaselineFile => _store.FilePath!;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ResumeAndCompletionRoundTripWithoutTouchingSetup()
    {
        string setup = Path.Combine(_paths.DataRoot, "setup.json");
        File.WriteAllText(setup, """{"fixture":true}""");
        var draft = PreviewedSnapshot();

        Assert.True(_store.Save(draft));
        var resumed = new StorageStore(_paths, Account, TestCatalogue).Load();
        Assert.Equal(StorageStep.AgentCheck, resumed.Step);
        Assert.Equal(draft.RequestId, resumed.RequestId);
        Assert.Equal(StorageReview.BuildPrompt(draft), StorageReview.BuildPrompt(resumed));
        Assert.True(StorageReview.TryRead(resumed, Reply(resumed), out var findings, out var error), error);
        var confirmed = StorageReview.Confirm(resumed with { Findings = findings, Step = StorageStep.Review }, DateTime.UtcNow);
        Assert.True(_store.Save(confirmed));

        var result = new StorageStore(_paths, Account, TestCatalogue).Load();
        Assert.Equal(StorageStep.Confirmed, result.Step);
        Assert.Equal(confirmed.ConfirmedUtc, result.ConfirmedUtc);
        Assert.Equal(confirmed.Findings[0], Assert.Single(result.Findings));
        Assert.Equal(ToolUse.InUse, result.Usage["v04"]);
        Assert.False(_store.Save(draft));
        Assert.Equal(StorageStep.Confirmed, _store.Load().Step);
        Assert.False(StorageReview.TryRead(result, Reply(resumed), out _, out _));
        Assert.Equal("""{"fixture":true}""", File.ReadAllText(setup));
        Assert.Equal(2, Directory.GetFiles(_paths.DataRoot).Length);
    }

    [Fact]
    public void APreviewedRequestSurvivesACompatibleCatalogueUpdateAndRuleRetirement()
    {
        var draft = PreviewedSnapshot();
        string prompt = StorageReview.BuildPrompt(draft);
        Assert.True(_store.Save(draft));
        Assert.DoesNotContain("knowledge", File.ReadAllText(BaselineFile), StringComparison.OrdinalIgnoreCase);

        string contents = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath));
        var previous = Assert.IsType<StorageInstallationCatalogue>(StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(contents)));
        var document = JsonNode.Parse(contents)!;
        document["revision"] = "2099-01-01.1";
        foreach (var rule in document["rules"]!.AsArray().Where(rule => (string?)rule!["variant"] == "v04"))
            rule!["retired"] = true;
        document["variants"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"v31","brand":"Example","product":"Example Tool","label":"Command line"}
            """));
        document["rules"]!.AsArray().Add(JsonNode.Parse("""
            {"kind":"globalPackage","variant":"v31","identity":"example-tool","method":"npm","command":"example-tool",
             "sources":["https://example.invalid/install"]}
            """));
        var recommendation = document["agentRecommendations"]!.AsArray().Single(item => (string?)item!["variant"] == "v04")!;
        recommendation["model"] = "Example Model 2";
        recommendation["effort"] = "High";
        var guide = document["evidence"]!.AsArray().Single(item => (string?)item!["kind"] == "TargetCreated")!;
        guide["events"] = new JsonArray(JsonValue.Create("creation"));
        var updated = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
        Assert.True(previous.IsCompatibleSuccessor(updated));
        Assert.DoesNotContain(updated.RulesFor("globalPackage"), rule => rule.Variant == "v04");

        var resumed = new StorageStore(_paths, Account, _ => updated).Load();
        Assert.Equal(draft.RequestId, resumed.RequestId);
        Assert.Equal(draft.PreviewedRequestId, resumed.PreviewedRequestId);
        Assert.Equal(prompt, StorageReview.BuildPrompt(resumed));
        Assert.Equal("Example Model 2", resumed.Inventory!.Knowledge!.Recommendation(AgentChoice.Codex)!.Model);
        Assert.Equal(draft.ReviewGrant!.Profile, StorageReview.Recommendation(resumed, AgentChoice.Codex));
        Assert.True(StorageReview.TryRead(resumed, Reply(draft), out _, out var error), error);

        var renewed = StorageReview.Consent(StorageReview.Consent(resumed, false), true);
        Assert.NotEqual(resumed.RequestId, renewed.RequestId);
        Assert.Equal("Example Model 2", renewed.ReviewGrant!.Profile.Model);
        Assert.Equal("High", renewed.ReviewGrant.Profile.Effort);
        Assert.Contains("\"events\":[\"creation\"]", StorageReview.BuildPrompt(renewed), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("A request to search the PC")]
    public void AStoredGrantCannotSubstituteItsEvidenceGuide(string eventName)
    {
        Assert.True(_store.Save(PreviewedSnapshot()));
        var document = JsonNode.Parse(File.ReadAllText(BaselineFile))!;
        var reviewGrant = document["baseline"]!["reviewGrant"];
        Assert.NotNull(reviewGrant);
        var guide = reviewGrant["evidenceGuide"]!.AsArray().Single(item => (string?)item!["kind"] == "TargetCreated")!;
        guide["events"] = new JsonArray(JsonValue.Create(eventName));
        File.WriteAllText(BaselineFile, document.ToJsonString());

        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.True(_store.LoadFailed);
    }

    [Fact]
    public void AStoredGrantCannotSubstituteItsConsentedModel()
    {
        Assert.True(_store.Save(PreviewedSnapshot()));
        var document = JsonNode.Parse(File.ReadAllText(BaselineFile))!;
        document["baseline"]!["reviewGrant"]!["profile"]!["model"] = "Example Different Model";
        File.WriteAllText(BaselineFile, document.ToJsonString());

        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.True(_store.LoadFailed);
    }

    [Fact]
    public async Task APreviewedRequestAcceptsItsOriginalReplyAfterReopeningTheStore()
    {
        var grant = GrantedSnapshot();
        Assert.True(_store.Save(grant));
        string reply = Reply(grant);
        using (var opening = new StorageWizardSession(new NoDiscovery(), _store, upgrade: true))
        {
            Assert.Contains(grant.RequestId, opening.PreviewPrompt(), StringComparison.Ordinal);
            opening.RequestPreviewShown(grant.RequestId);
            Assert.True(opening.SaveForLater());
        }

        var reopenedStore = new StorageStore(_paths, Account, TestCatalogue);
        using var reopened = new StorageWizardSession(new NoDiscovery(), reopenedStore, upgrade: true);
        Assert.Equal(StorageStep.AgentCheck, reopened.State.Step);
        Assert.Equal(grant.RequestId, reopened.State.RequestId);
        Assert.True(reopened.CanAdvance);
        await reopened.NextAsync(reply);

        Assert.Equal(StorageStep.Review, reopened.State.Step);
        Assert.Equal(new DateOnly(2025, 8, 8), Assert.Single(reopened.State.Findings).Date);
        Assert.Null(reopened.State.ConfirmedUtc);
        Assert.Equal(StorageStep.Review, reopenedStore.Load().Step);
    }

    [Fact]
    public void ABackStepRetainsVerifiedFindingsForTheSameSnapshot()
    {
        var granted = PreviewedSnapshot();
        Assert.True(StorageReview.TryRead(granted, Reply(granted), out var findings, out var error), error);
        var earlier = granted with { Step = StorageStep.FindApps, Findings = findings };
        Assert.True(_store.Save(earlier));

        var resumed = _store.Load();
        Assert.Equal(StorageStep.FindApps, resumed.Step);
        Assert.Equal(Assert.Single(findings), Assert.Single(resumed.Findings));
        Assert.Empty(StorageReview.BuildPrompt(resumed));
        Assert.False(StorageReview.TryRead(resumed with { Step = StorageStep.AgentCheck }, Reply(granted), out _, out _));
    }

    [Fact]
    public void AnInterruptedReplacementLeavesTheOldCheckpointAndNoTemporaryFile()
    {
        Assert.True(_store.Save(new() { Step = StorageStep.Drives }));
        using var lockFile = File.Open(BaselineFile, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.False(_store.Save(new() { Step = StorageStep.Purpose }));
        Assert.Equal(StorageStep.Drives, _store.Load().Step);
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public void EachAccountResumesItsOwnBaseline()
    {
        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.False(_store.LoadFailed);
        Assert.True(_store.Save(new() { Step = StorageStep.Drives }));

        var other = new StorageStore(_paths, "Another Storage Account", TestCatalogue);
        Assert.Equal(StorageStep.Welcome, other.Load().Step);
        Assert.False(other.LoadFailed);
        Assert.True(other.Save(new() { Step = StorageStep.Purpose }));

        Assert.Equal(StorageStep.Drives, _store.Load().Step);
        Assert.Equal(StorageStep.Purpose, other.Load().Step);
        Assert.DoesNotContain(Account, BaselineFile, StringComparison.Ordinal);
        Assert.DoesNotContain(Account, File.ReadAllText(BaselineFile), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingAccountDoesNotUseSharedData()
    {
        var withoutAccount = new StorageStore(_paths, account: null);
        Assert.Equal(StorageStep.Welcome, withoutAccount.Load().Step);
        Assert.True(withoutAccount.LoadFailed);
        Assert.False(withoutAccount.Save(new() { Step = StorageStep.Purpose }));
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public void AnInvalidSavePreservesThePriorCheckpoint()
    {
        var valid = new StorageBaseline { Step = StorageStep.Environment };
        Assert.True(_store.Save(valid));

        var invalid = valid with { Step = StorageStep.Confirmed, ConfirmedUtc = DateTime.UtcNow };
        Assert.False(_store.Save(invalid));
        Assert.Equal(StorageStep.Environment, _store.Load().Step);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"version":9,"baseline":{}}""")]
    [InlineData("""{"version":1,"version":1,"baseline":{}}""")]
    [InlineData("""{"version":1,"baseline":{"step":14}}""")]
    public void InvalidPersistenceIsReadAsAnEmptyBaseline(string content)
    {
        File.WriteAllText(BaselineFile, content);
        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.True(_store.LoadFailed);
        Assert.False(_store.Save(new() { Step = StorageStep.Environment }));
        Assert.Equal(content, File.ReadAllText(BaselineFile));
    }

    [Fact]
    public void ATemporarilyUnreadableBaselineIsKept()
    {
        Assert.True(_store.Save(new() { Step = StorageStep.Drives }));
        using (File.Open(BaselineFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(StorageStep.Welcome, _store.Load().Step);
            Assert.True(_store.LoadFailed);
            Assert.False(_store.Save(new() { Step = StorageStep.Purpose }));
        }

        Assert.False(_store.Save(new() { Step = StorageStep.Purpose }));
        Assert.True(_store.LoadFailed);
        Assert.Equal(StorageStep.Drives, _store.Load().Step);
        Assert.False(_store.LoadFailed);
        Assert.True(_store.Save(new() { Step = StorageStep.Purpose }));
        Assert.Equal(StorageStep.Purpose, _store.Load().Step);
    }

    [Fact]
    public void OversizePersistenceIsReadAsAnEmptyBaseline()
    {
        File.WriteAllText(BaselineFile, new string(' ', 300_000));
        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
    }

    [Fact]
    public void PersistenceRevalidatesTheMethodAndDateBeforeRestoringCompletion()
    {
        var granted = PreviewedSnapshot();
        Assert.True(StorageReview.TryRead(granted, Reply(granted), out var findings, out var error), error);
        var confirmed = StorageReview.Confirm(granted with { Findings = findings, Step = StorageStep.Review }, DateTime.UtcNow);
        Assert.True(_store.Save(confirmed));
        var saved = JsonNode.Parse(File.ReadAllText(BaselineFile))!;
        saved["baseline"]!["findings"]![0]!["date"] = "2025-08-09";
        File.WriteAllText(BaselineFile, saved.ToJsonString());

        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
    }

    [Fact]
    public void PersistenceRequiresTheMatchingPreviewForAcceptedFindings()
    {
        var grant = PreviewedSnapshot();
        Assert.True(StorageReview.TryRead(grant, Reply(grant), out var findings, out var error), error);
        var review = grant with { Step = StorageStep.Review, Findings = findings };
        Assert.False(_store.Save(review with { PreviewedRequestId = "" }));
        Assert.True(_store.Save(review));

        var saved = JsonNode.Parse(File.ReadAllText(BaselineFile))!;
        saved["baseline"]!["previewedRequestId"] = "";
        File.WriteAllText(BaselineFile, saved.ToJsonString());
        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.True(_store.LoadFailed);
    }

    [Fact]
    public void PersistenceDoesNotFollowALinkAtTheFile()
    {
        string other = Path.Combine(_root, "fixture-other");
        Directory.CreateDirectory(other);
        string marker = Path.Combine(other, "marker.txt");
        File.WriteAllText(marker, "fixture");
        Links.Junction(BaselineFile, other);
        try
        {
            Assert.Equal(StorageStep.Welcome, _store.Load().Step);
            Assert.True(_store.LoadFailed);
            Assert.False(_store.Save(new() { Step = StorageStep.Environment }));
            Assert.Equal("fixture", File.ReadAllText(marker));
        }
        finally { Links.DeleteLinkOnly(BaselineFile); }
    }

    private static StorageInstallationCatalogue? TestCatalogue(StorageDiscoveryBudget budget) =>
        StorageInstallationCatalogue.Parse(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath)));

    private static StorageBaseline GrantedSnapshot() => StorageReview.Consent(new StorageBaseline
    {
        Step = StorageStep.AgentCheck,
        Environment = new([new("Q:", "Example volume", "NTFS")], [], false),
        Inventory = new([new("i001", "v04", "Codex", "Command line", "npm", "Q:", MethodEvidence.Likely,
            [new("GlobalPackage", null), new("TargetCreated", new DateOnly(2025, 8, 8))])], false) { Knowledge = TestCatalogue(new StorageDiscoveryBudget(default))!.Knowledge },
        Agent = AgentChoice.Codex,
        Usage = new() { ["v04"] = ToolUse.InUse }
    }, true);

    private static StorageBaseline PreviewedSnapshot()
    {
        var grant = GrantedSnapshot();
        return StorageReview.MarkPreviewed(grant, grant.RequestId);
    }

    private static string Reply(StorageBaseline state) => $$"""
        {"requestId":"{{state.RequestId}}","findings":[{"id":"i001","method":"npm","date":"2025-08-08","basis":"TargetCreated","gap":"None"}]}
        """;

    private sealed class NoDiscovery : IStorageDiscovery
    {
        public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token) => throw new NotSupportedException();
    }
}
