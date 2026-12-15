using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    private string ArchiveFile => BaselineFile + ".previous";

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void EachAccountClearsBothCheckpointsOnceForTheLatestInstall()
    {
        Guid? generation = null;
        StorageStore Open(string account) => new(_paths, account, TestCatalogue, () => generation);
        var first = Open(Account);
        var second = Open("Example Other Account");
        var draft = PreviewedSnapshot();
        Assert.True(first.Save(draft));
        Assert.True(second.Save(draft));
        File.Copy(first.FilePath!, ArchiveFile);
        string settings = Path.Combine(_paths.DataRoot, "settings.json");
        File.WriteAllText(settings, "existing settings");

        generation = Guid.NewGuid();
        generation = Guid.NewGuid();
        var fresh = Open(Account);
        Assert.Equal(StorageStep.Welcome, fresh.Load().Step);
        Assert.False(fresh.LoadFailed);
        Assert.False(File.Exists(BaselineFile));
        Assert.False(File.Exists(ArchiveFile));
        Assert.True(File.Exists(second.FilePath));
        Assert.True(fresh.Save(draft));
        Assert.Equal(draft.RequestId, Open(Account).Load().RequestId);
        Assert.Equal(StorageStep.Welcome, Open("Example Other Account").Load().Step);
        Assert.False(File.Exists(second.FilePath));
        Assert.Equal("existing settings", File.ReadAllText(settings));
    }

    [Fact]
    public void AWriterWithNoCheckpointCannotSaveAcrossAnInstall()
    {
        Guid? generation = null;
        var stale = new StorageStore(_paths, Account, TestCatalogue, () => generation);
        Assert.Equal(StorageStep.Welcome, stale.Load().Step);

        generation = Guid.NewGuid();
        var fresh = new StorageStore(_paths, Account, TestCatalogue, () => generation);
        Assert.Equal(StorageStep.Welcome, fresh.Load().Step);
        Assert.False(stale.Save(PreviewedSnapshot()));
        Assert.True(fresh.Save(PreviewedSnapshot()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnsafeOrLockedBackupBlocksOldResultsAndAllowsRetry(bool unsafeDirectory)
    {
        Guid? generation = null;
        var store = new StorageStore(_paths, Account, TestCatalogue, () => generation);
        Assert.True(store.Save(PreviewedSnapshot()));
        generation = Guid.NewGuid();

        if (unsafeDirectory) Directory.CreateDirectory(ArchiveFile);
        using (var held = unsafeDirectory ? null : File.Open(ArchiveFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            Assert.Equal(StorageStep.Welcome, store.Load().Step);
            Assert.True(store.LoadFailed);
            Assert.False(store.Save(PreviewedSnapshot()));
            Assert.True(File.Exists(BaselineFile));
        }

        if (unsafeDirectory) Directory.Delete(ArchiveFile);
        Assert.Equal(StorageStep.Welcome, store.Load().Step);
        Assert.False(store.LoadFailed);
        Assert.False(File.Exists(BaselineFile));
        Assert.False(File.Exists(ArchiveFile));
    }

    [Fact]
    public void AReceiptWriteInterruptionLeavesNoOldResultsAndRetries()
    {
        Guid? generation = null;
        var store = new StorageStore(_paths, Account, TestCatalogue, () => generation);
        Assert.True(store.Save(PreviewedSnapshot()));
        File.Copy(BaselineFile, ArchiveFile);
        generation = Guid.NewGuid();
        string temporaryReceipt = BaselineFile + ".generation.tmp";
        Directory.CreateDirectory(temporaryReceipt);

        Assert.Equal(StorageStep.Welcome, store.Load().Step);
        Assert.True(store.LoadFailed);
        Assert.False(File.Exists(BaselineFile));
        Assert.False(File.Exists(ArchiveFile));
        Directory.Delete(temporaryReceipt);

        Assert.Equal(StorageStep.Welcome, store.Load().Step);
        Assert.False(store.LoadFailed);
        Assert.True(store.Save(PreviewedSnapshot()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad receipt")]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("3E27181EC05A40969FE076AEA87AE4F1")]
    [InlineData("3e27181e-c05a-4096-9fe0-76aea87ae4f1")]
    [InlineData("3e27181ec05a40969fe076aea87ae4f1\n")]
    public void ADamagedReceiptKeepsBothCheckpointsIntact(string damaged)
    {
        var generation = Guid.NewGuid();
        var store = new StorageStore(_paths, Account, TestCatalogue, () => generation);
        store.Load();
        Assert.True(store.Save(PreviewedSnapshot()));
        File.Copy(BaselineFile, ArchiveFile);
        string original = File.ReadAllText(BaselineFile);
        string receipt = BaselineFile + ".generation";
        File.WriteAllText(receipt, damaged);

        var reopened = new StorageStore(_paths, Account, TestCatalogue, () => generation);
        Assert.Equal(StorageStep.Welcome, reopened.Load().Step);
        Assert.True(reopened.LoadFailed);
        Assert.False(reopened.Save(PreviewedSnapshot()));
        Assert.Equal(original, File.ReadAllText(BaselineFile));
        Assert.Equal(original, File.ReadAllText(ArchiveFile));
        Assert.Equal(damaged, File.ReadAllText(receipt));
    }

    [Theory]
    [InlineData("1.2.0-beta.3", true)]
    [InlineData("1.2.0-beta.3+df919d", true)]
    [InlineData("1.2.0", false)]
    [InlineData("1.2.0-rc.3", false)]
    [InlineData("1.2.0-beta.3.preview", false)]
    [InlineData("1.2.0-beta.", false)]
    [InlineData("1.2.0-beta.3x", false)]
    public void OnlyTheExactBetaPrereleaseEnablesReset(string version, bool expected) =>
        Assert.Equal(expected, BetaInstallGeneration.IsBeta(version));

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void ADeferredMarkerNeedsTheCompletedMoveAndItsOwnExecutable(bool stageRemains, bool replacementActive, bool activates)
    {
        const string identity = "1234567890abcdef1234567890abcdef1234567890abcdef";
        const string stamp = "20261214010203004";
        var generation = Guid.Parse("6f606d21-9f50-4d58-927d-3b42dd401c81");
        string marker = $"{generation:N}\n1.2.0-beta.3\n{identity}\n{stamp}";
        Assert.Equal(activates ? generation : (Guid?)null,
            BetaInstallGeneration.Activated(marker, "1.2.0-beta.3", deferred: true,
                stage => stage == stamp && stageRemains,
                () => replacementActive ? identity : new string('0', 48)));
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
        Assert.Contains("\"events\":[\"packageRecord\"]", StorageReview.BuildPrompt(renewed), StringComparison.Ordinal);
        Assert.DoesNotContain("TargetCreated", StorageReview.BuildPrompt(renewed), StringComparison.Ordinal);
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
        var guide = reviewGrant["evidenceGuide"]!.AsArray().Single(item => (string?)item!["kind"] == "GlobalPackage")!;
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
        var finding = Assert.Single(reopened.State.Findings);
        Assert.Equal("GlobalPackage", finding.Basis);
        Assert.Null(finding.Date);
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
    public void ADelayedDraftCannotReplaceAcceptedAgentFindings()
    {
        var draft = PreviewedSnapshot();
        Assert.True(_store.Save(draft));
        var delayedStore = new StorageStore(_paths, Account, TestCatalogue);
        var delayed = delayedStore.Load();
        Assert.Equal(StorageStep.AgentCheck, delayed.Step);
        Assert.True(StorageReview.TryRead(draft, Reply(draft), out var findings, out var error), error);
        Assert.True(_store.Save(draft with { Step = StorageStep.Review, Findings = findings }));

        Assert.False(delayedStore.Save(delayed));
        var latest = _store.Load();
        Assert.Equal(StorageStep.Review, latest.Step);
        Assert.Equal(Assert.Single(findings), Assert.Single(latest.Findings));
    }

    [Fact]
    public void TwoLocalConfirmationsAtTheSameTimeAreDifferentWhenUsageChanges()
    {
        var review = StorageReview.Consent(GrantedSnapshot(), false) with { Step = StorageStep.Review, Agent = AgentChoice.None };
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var first = StorageReview.Confirm(review, time);
        var second = StorageReview.Confirm(review with { Usage = new() { ["v04"] = ToolUse.NotInUse } }, time);
        Assert.Equal(StorageStep.Confirmed, second.Step);
        Assert.True(_store.Save(first));

        Assert.True(_store.Save(first));
        Assert.False(_store.Save(second));
        Assert.Equal(ToolUse.InUse, _store.Load().Usage["v04"]);
    }

    [Fact]
    public void AnInterruptedReplacementLeavesTheOldCheckpointAndNoTemporaryFile()
    {
        Assert.True(_store.Save(new() { Step = StorageStep.DriveActivity }));
        using var lockFile = File.Open(BaselineFile, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.False(_store.Save(new() { Step = StorageStep.Purpose }));
        Assert.Equal(StorageStep.DriveActivity, _store.Load().Step);
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public void EachAccountResumesItsOwnBaseline()
    {
        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.False(_store.LoadFailed);
        Assert.True(_store.Save(new() { Step = StorageStep.DriveActivity }));

        var other = new StorageStore(_paths, "Another Storage Account", TestCatalogue);
        Assert.Equal(StorageStep.Welcome, other.Load().Step);
        Assert.False(other.LoadFailed);
        Assert.True(other.Save(new() { Step = StorageStep.Purpose }));

        Assert.Equal(StorageStep.DriveActivity, _store.Load().Step);
        Assert.Equal(StorageStep.Purpose, other.Load().Step);
        Assert.DoesNotContain(Account, BaselineFile, StringComparison.Ordinal);
        Assert.DoesNotContain(Account, File.ReadAllText(BaselineFile), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingAccountDoesNotUseSharedData()
    {
        var withoutAccount = new StorageStore(_paths, account: null);
        Assert.True(withoutAccount.AccountUnavailable);
        Assert.True(withoutAccount.LoadFailed);
        Assert.False(withoutAccount.CanStartAgain);
        Assert.Equal(StorageStep.Welcome, withoutAccount.Load().Step);
        Assert.True(withoutAccount.LoadFailed);
        Assert.False(withoutAccount.Save(new() { Step = StorageStep.Purpose }));
        Assert.False(withoutAccount.TryStartAgain());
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
        Assert.True(_store.Save(new() { Step = StorageStep.DriveActivity }));
        using (File.Open(BaselineFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(StorageStep.Welcome, _store.Load().Step);
            Assert.True(_store.LoadFailed);
            Assert.False(_store.CanStartAgain);
            Assert.False(_store.TryStartAgain());
            Assert.False(_store.Save(new() { Step = StorageStep.Purpose }));
        }

        Assert.False(_store.Save(new() { Step = StorageStep.Purpose }));
        Assert.True(_store.LoadFailed);
        Assert.Equal(StorageStep.DriveActivity, _store.Load().Step);
        Assert.False(_store.LoadFailed);
        Assert.True(_store.Save(new() { Step = StorageStep.Purpose }));
        Assert.Equal(StorageStep.Purpose, _store.Load().Step);
    }

    [Fact]
    public void OversizePersistenceIsReadAsAnEmptyBaseline()
    {
        File.WriteAllText(BaselineFile, new string(' ', 300_000));
        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.True(_store.LoadFailed);
        Assert.False(_store.CanStartAgain);
        Assert.False(_store.TryStartAgain());
        Assert.True(File.Exists(BaselineFile));
        Assert.False(File.Exists(ArchiveFile));
    }

    [Fact]
    public void APreviewedDraftFromThePreviousCatalogueResumesWithTheCurrentDeployedCatalogue()
    {
        var previous = PreviousCatalogue();
        var deployed = Assert.IsType<StorageInstallationCatalogue>(StorageInstallationCatalogue.LoadDeployed(new(default)));
        Assert.True(previous.IsCompatibleSuccessor(deployed));
        var draft = PreviewedSnapshot(previous.Knowledge);
        Assert.True(new StorageStore(_paths, Account, _ => previous).Save(draft));

        var updatedStore = new StorageStore(_paths, Account, _ => deployed);
        var resumed = updatedStore.Load();
        Assert.False(updatedStore.LoadFailed);
        Assert.Same(deployed.Knowledge, resumed.Inventory!.Knowledge);
        Assert.Equal(draft.PreviewedRequestId, resumed.PreviewedRequestId);
        Assert.Equal(StorageReview.BuildPrompt(draft), StorageReview.BuildPrompt(resumed));
        Assert.True(StorageReview.TryRead(resumed, Reply(draft), out _, out var error), error);
    }

    [Fact]
    public void AnIncompatibleCatalogueAllowsRestartWithTheEarlierDraftKeptInArchive()
    {
        var previous = PreviousCatalogue();
        var draft = PreviewedSnapshot(previous.Knowledge);
        Assert.True(new StorageStore(_paths, Account, _ => previous).Save(draft));
        byte[] original = File.ReadAllBytes(BaselineFile);
        string setup = Path.Combine(_paths.DataRoot, "setup.json");
        File.WriteAllText(setup, "Example setup");

        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath)))!;
        var variant = document["variants"]!.AsArray().Single(item => (string?)item!["id"] == "v04")!;
        variant["label"] = "Example replacement label";
        var incompatible = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
        Assert.False(previous.IsCompatibleSuccessor(incompatible));
        var updatedStore = new StorageStore(_paths, Account, _ => incompatible);
        Assert.Equal(StorageStep.Welcome, updatedStore.Load().Step);
        Assert.True(updatedStore.LoadFailed);
        Assert.True(updatedStore.CanStartAgain);

        Assert.True(updatedStore.TryStartAgain());
        Assert.False(updatedStore.LoadFailed);
        Assert.False(updatedStore.CanStartAgain);
        Assert.False(File.Exists(BaselineFile));
        Assert.Equal(original, File.ReadAllBytes(ArchiveFile));
        Assert.Equal("Example setup", File.ReadAllText(setup));
        Assert.True(updatedStore.Save(new() { Step = StorageStep.Invitation }));
        Assert.Equal(StorageStep.Invitation, updatedStore.Load().Step);
    }

    [Fact]
    public void RestartingTwiceKeepsOnlyTheLatestConfirmedBaseline()
    {
        var review = new StorageBaseline
        {
            Step = StorageStep.Review,
            Environment = new([], [], false),
            Inventory = new([], false)
        };
        var first = StorageReview.Confirm(review, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.True(_store.Save(first));
        Assert.Equal(StorageStep.Confirmed, _store.Load().Step);
        byte[] firstBytes = File.ReadAllBytes(BaselineFile);
        Assert.True(_store.TryStartAgain());
        Assert.Equal(firstBytes, File.ReadAllBytes(ArchiveFile));

        var second = StorageReview.Confirm(review, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        Assert.True(_store.Save(second));
        byte[] secondBytes = File.ReadAllBytes(BaselineFile);
        Assert.True(_store.TryStartAgain());
        Assert.Equal(ArchiveFile, Assert.Single(Directory.GetFiles(_paths.DataRoot)));
        Assert.Equal(secondBytes, File.ReadAllBytes(ArchiveFile));
        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
    }

    [Fact]
    public void RestartDoesNotArchiveAChangedCheckpointEvenIfItsSizeStaysTheSame()
    {
        File.WriteAllText(BaselineFile, "{");
        _store.Load();
        Assert.True(_store.LoadFailed);
        File.WriteAllText(BaselineFile, "[");

        Assert.False(_store.TryStartAgain());
        Assert.Equal("[", File.ReadAllText(BaselineFile));
        Assert.False(File.Exists(ArchiveFile));
    }

    [Fact]
    public void RestartDoesNotArchiveAReplacementWithTheSameBytes()
    {
        File.WriteAllText(BaselineFile, "{");
        File.WriteAllText(ArchiveFile, "Example prior archive");
        _store.Load();
        Assert.True(_store.CanStartAgain);
        byte[] original = File.ReadAllBytes(BaselineFile);
        string replacement = Path.Combine(_paths.DataRoot, "replacement.json");
        File.WriteAllBytes(replacement, original);
        File.Move(replacement, BaselineFile, overwrite: true);

        Assert.False(_store.TryStartAgain());
        Assert.Equal(original, File.ReadAllBytes(BaselineFile));
        Assert.Equal("Example prior archive", File.ReadAllText(ArchiveFile));
    }

    [Fact]
    public void AReadableDraftCannotBeRestarted()
    {
        Assert.True(_store.Save(new() { Step = StorageStep.Invitation }));
        Assert.Equal(StorageStep.Invitation, _store.Load().Step);

        Assert.False(_store.CanStartAgain);
        Assert.False(_store.TryStartAgain());
        Assert.True(File.Exists(BaselineFile));
        Assert.False(File.Exists(ArchiveFile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestartCannotMoveOrReplaceAFileWithAnotherHardLink(bool archiveIsLinked)
    {
        string marker = Path.Combine(_root, "marker.txt");
        File.WriteAllText(BaselineFile, "{");
        if (archiveIsLinked)
        {
            File.WriteAllText(marker, "Example previous file");
            Links.HardLink(ArchiveFile, marker);
        }
        else
            Links.HardLink(marker, BaselineFile);

        _store.Load();
        Assert.True(_store.LoadFailed);
        Assert.Equal(archiveIsLinked, _store.CanStartAgain);
        Assert.False(_store.TryStartAgain());
        Assert.Equal("{", File.ReadAllText(BaselineFile));
        Assert.Equal(archiveIsLinked ? "Example previous file" : "{", File.ReadAllText(marker));
    }

    [Fact]
    public void RestartCannotReplaceALinkAtTheArchivePath()
    {
        File.WriteAllText(BaselineFile, "{");
        string other = Directory.CreateDirectory(Path.Combine(_root, "example-other")).FullName;
        string marker = Path.Combine(other, "marker.txt");
        File.WriteAllText(marker, "Example marker");
        Links.Junction(ArchiveFile, other);
        try
        {
            _store.Load();
            Assert.True(_store.LoadFailed);
            Assert.False(_store.TryStartAgain());
            Assert.Equal("{", File.ReadAllText(BaselineFile));
            Assert.Equal("Example marker", File.ReadAllText(marker));
        }
        finally { Links.DeleteLinkOnly(ArchiveFile); }
    }

    [Fact]
    public void PersistenceRejectsDateEvidenceInANewAcceptedReview()
    {
        var granted = PreviewedSnapshot();
        Assert.True(StorageReview.TryRead(granted, Reply(granted), out var findings, out var error), error);
        var confirmed = StorageReview.Confirm(granted with { Findings = findings, Step = StorageStep.Review }, DateTime.UtcNow);
        Assert.True(_store.Save(confirmed));
        var saved = JsonNode.Parse(File.ReadAllText(BaselineFile))!;
        var result = saved["baseline"]!["findings"]![0]!;
        result["date"] = "2025-08-08";
        result["basis"] = "TargetCreated";
        result["gap"] = "None";
        File.WriteAllText(BaselineFile, saved.ToJsonString());

        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
    }

    [Fact]
    public void RevisitingAnAcceptedLegacyReviewKeepsItsResult()
    {
        var legacy = LegacySnapshot() with
        {
            Step = StorageStep.Confirmed,
            ConfirmedUtc = DateTime.UnixEpoch.AddDays(1),
            Findings = [new("i001", "npm", new DateOnly(2025, 8, 8), "TargetCreated", "None")]
        };
        Assert.True(_store.Save(legacy));
        using var opened = new StorageWizardSession(new NoDiscovery(), new StorageStore(_paths, Account, TestCatalogue), upgrade: true);

        Assert.False(opened.LoadFailed);
        Assert.Equal(StorageStep.Confirmed, opened.State.Step);
        Assert.Equal(Assert.Single(legacy.Findings), Assert.Single(opened.State.Findings));
        Assert.False(opened.CanPreview);
    }

    [Fact]
    public async Task ReopeningAnUnansweredLegacyRequestRequiresNewConsentAndPreview()
    {
        var legacy = LegacySnapshot();
        Assert.True(_store.Save(legacy));
        using var opened = new StorageWizardSession(new NoDiscovery(), new StorageStore(_paths, Account, TestCatalogue), upgrade: true);

        Assert.False(opened.LoadFailed);
        Assert.Equal(StorageStep.AgentCheck, opened.State.Step);
        Assert.False(opened.State.PlanConfirmed);
        Assert.False(opened.CanPreview);
        Assert.Empty(opened.State.PreviewedRequestId);
        Assert.False(opened.CanAdvance);
        Assert.Empty(opened.PreviewPrompt());
        opened.Consent(true);
        Assert.NotEqual(legacy.RequestId, opened.State.RequestId);
        Assert.False(opened.CanAdvance);
        opened.RequestPreviewShown(opened.State.RequestId);
        Assert.True(opened.CanAdvance);

        await opened.NextAsync(Reply(legacy));
        Assert.Equal(StorageStep.AgentCheck, opened.State.Step);
        Assert.Empty(opened.State.Findings);
        await opened.NextAsync(Reply(opened.State));
        Assert.Equal(StorageStep.Review, opened.State.Step);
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
            Assert.False(_store.CanStartAgain);
            Assert.False(_store.Save(new() { Step = StorageStep.Environment }));
            Assert.False(_store.TryStartAgain());
            Assert.Equal("fixture", File.ReadAllText(marker));
        }
        finally { Links.DeleteLinkOnly(BaselineFile); }
    }

    [Theory]
    [InlineData(FileAttributes.Archive, true)]
    [InlineData(FileAttributes.Archive | FileAttributes.Offline, false)]
    public void OfflineCheckpointMetadataDoesNotAllowReading(FileAttributes attributes, bool expected)
    {
        var facts = new NoFollow.Facts(attributes, 1, 16, default, default);

        Assert.Equal(expected, StorageStore.CanReadCheckpoint(facts));
    }

    private static StorageInstallationCatalogue? TestCatalogue(StorageDiscoveryBudget budget) =>
        StorageInstallationCatalogue.Parse(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath)));

    private static StorageInstallationCatalogue PreviousCatalogue() => Assert.IsType<StorageInstallationCatalogue>(
        StorageInstallationCatalogue.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "storage-2026-12-14.2.json"))));

    private static StorageBaseline GrantedSnapshot(StorageKnowledge? knowledge = null) => StorageReview.Consent(new StorageBaseline
    {
        Step = StorageStep.AgentCheck,
        Environment = new([new("Q:", "Example volume", "NTFS")], [], false),
        Inventory = new([new("i001", "v04", "Codex", "Command line", "npm", "Q:", MethodEvidence.Likely,
            [new("GlobalPackage", null), new("TargetCreated", new DateOnly(2025, 8, 8))])], false) { Knowledge = knowledge ?? TestCatalogue(new StorageDiscoveryBudget(default))!.Knowledge },
        Agent = AgentChoice.Codex,
        Usage = new() { ["v04"] = ToolUse.InUse }
    }, true);

    private static StorageBaseline PreviewedSnapshot(StorageKnowledge? knowledge = null)
    {
        var grant = GrantedSnapshot(knowledge);
        return StorageReview.MarkPreviewed(grant, grant.RequestId);
    }

    private static StorageBaseline LegacySnapshot()
    {
        var example = PreviewedSnapshot();
        var grant = new StorageReviewGrant(example.ReviewGrant!.Profile,
        [
            new("GlobalPackage", "globalPackageManifest", ["packageRecord"]),
            new("TargetCreated", "fileMetadata", ["creation", "copy", "update"]),
        ]);
        byte[] input = JsonSerializer.SerializeToUtf8Bytes(new
        {
            example.RequestId,
            example.Agent,
            example.Environment,
            example.Inventory,
            ReviewGrant = new { grant.Profile, grant.EvidenceGuide },
            Usage = example.Usage.OrderBy(answer => answer.Key, StringComparer.Ordinal)
        });
        return example with { ReviewGrant = grant, RequestFingerprint = Convert.ToHexString(SHA256.HashData(input)) };
    }

    private static string Reply(StorageBaseline state) => $$"""
        {"version":2,"requestId":"{{state.RequestId}}","findings":[{"id":"i001","method":"npm","basis":"GlobalPackage"}]}
        """;

    private sealed class NoDiscovery : IStorageDiscovery
    {
        public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token) => throw new NotSupportedException();
    }
}
