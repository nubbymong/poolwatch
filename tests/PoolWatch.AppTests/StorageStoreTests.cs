using PoolWatch.Core.Storage;
using PoolWatch.Engine;
using PoolWatch.Engine.Storage;

namespace PoolWatch.AppTests;

public sealed class StorageStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-storage-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly StorageStore _store;

    public StorageStoreTests()
    {
        _paths = new AppPaths(Path.Combine(_root, "data"), outDir: null, secure: false);
        _store = new StorageStore(_paths);
    }

    private string BaselineFile => Path.Combine(_paths.DataRoot, StorageStore.FileName);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ResumeAndCompletionRoundTripWithoutTouchingSetup()
    {
        string setup = Path.Combine(_paths.DataRoot, "setup.json");
        File.WriteAllText(setup, """{"fixture":true}""");
        var draft = GrantedSnapshot();

        Assert.True(_store.Save(draft));
        var resumed = new StorageStore(_paths).Load();
        Assert.Equal(StorageStep.AgentCheck, resumed.Step);
        Assert.Equal(draft.RequestId, resumed.RequestId);
        Assert.Equal(StorageReview.BuildPrompt(draft), StorageReview.BuildPrompt(resumed));
        Assert.True(StorageReview.TryRead(resumed, Reply(resumed), out var findings, out var error), error);
        var confirmed = StorageReview.Confirm(resumed with { Findings = findings, Step = StorageStep.Review }, DateTime.UtcNow);
        Assert.True(_store.Save(confirmed));

        var result = new StorageStore(_paths).Load();
        Assert.Equal(StorageStep.Confirmed, result.Step);
        Assert.Equal(confirmed.ConfirmedUtc, result.ConfirmedUtc);
        Assert.Equal(confirmed.Findings[0], Assert.Single(result.Findings));
        Assert.Equal(ToolUse.InUse, result.Usage["v04"]);
        Assert.False(StorageReview.TryRead(result, Reply(resumed), out _, out _));
        Assert.Equal("""{"fixture":true}""", File.ReadAllText(setup));
        Assert.Equal(2, Directory.GetFiles(_paths.DataRoot).Length);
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
        Assert.Equal(content, File.ReadAllText(BaselineFile));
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
        var granted = GrantedSnapshot();
        Assert.True(StorageReview.TryRead(granted, Reply(granted), out var findings, out var error), error);
        var confirmed = StorageReview.Confirm(granted with { Findings = findings, Step = StorageStep.Review }, DateTime.UtcNow);
        Assert.True(_store.Save(confirmed));
        string content = File.ReadAllText(BaselineFile);
        int lastDate = content.LastIndexOf("2025-08-08", StringComparison.Ordinal);
        Assert.True(lastDate >= 0);
        File.WriteAllText(BaselineFile, content[..lastDate] + "2025-08-09" + content[(lastDate + 10)..]);

        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
    }

    [Fact]
    public void PersistenceDoesNotFollowALinkAtTheFile()
    {
        string other = Path.Combine(_root, "fixture-other");
        Directory.CreateDirectory(other);
        string marker = Path.Combine(other, "marker.txt");
        File.WriteAllText(marker, "fixture");
        Links.Junction(BaselineFile, other);

        Assert.Equal(StorageStep.Welcome, _store.Load().Step);
        Assert.False(_store.Save(new() { Step = StorageStep.Environment }));
        Assert.Equal("fixture", File.ReadAllText(marker));
    }

    private static StorageBaseline GrantedSnapshot() => StorageReview.Consent(new StorageBaseline
    {
        Step = StorageStep.AgentCheck,
        Environment = new([new("Q:", "Example volume", "NTFS")], [], false),
        Inventory = new([new("i001", "v04", "Codex", "Command line", "npm", "Q:", MethodEvidence.Likely,
            [new("GlobalPackage", null), new("TargetCreated", new DateOnly(2025, 8, 8))])], false),
        Agent = AgentChoice.Codex,
        Usage = new() { ["v04"] = ToolUse.InUse }
    }, true);

    private static string Reply(StorageBaseline state) => $$"""
        {"requestId":"{{state.RequestId}}","findings":[{"id":"i001","method":"npm","date":"2025-08-08","basis":"TargetCreated","gap":"None"}]}
        """;
}
