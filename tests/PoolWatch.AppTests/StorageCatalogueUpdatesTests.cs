using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage;
using PoolWatch.Engine;
using PoolWatch.Engine.Storage;

namespace PoolWatch.AppTests;

public sealed class StorageCatalogueUpdatesTests : IDisposable
{
    private const string Compatible = "2037-03-15.3";
    private const string Future = "2037-03-15.4";
    private const string Older = "2024-02-28.1";
    private const string Sha = "14c8e523c01992a1ed839ec0467a34fc1191b865";
    private const string Repo = "https://api.github.com/repositories/1435312349";
    private const string PointerUrl = Repo + "/contents/knowledge/storage/approved.json?ref=main";
    private const string ApprovalUrl = Repo + "/commits?sha=" + Sha + "&per_page=1";
    private const string PackUrl = Repo + "/contents/knowledge/storage/installation-catalogue.json?ref=" + Sha;
    private const string Raw = "application/vnd.github.raw+json";
    private const string Json = "application/vnd.github+json";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-storage-packs-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public StorageCatalogueUpdatesTests() =>
        _paths = new AppPaths(Path.Combine(_root, "data"), outDir: null, secure: false);

    private string CacheFile => Path.Combine(_paths.DataRoot, StorageCatalogueUpdates.CacheName);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task ViewingTheCurrentVersionIsOfflineUntilAnExplicitCheck()
    {
        byte[] pack = Pack(Compatible);
        var handler = ForPack(pack);
        var updates = Updates(handler);
        Assert.NotNull(Current(updates));
        Assert.Empty(handler.Requests);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));

        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await updates.CheckAsync(CancellationToken.None)).Outcome);
        Assert.Equal(Compatible, Current(updates));
        Assert.Equal(CacheFrame(pack), File.ReadAllBytes(CacheFile));
        Assert.Equal(new[] { (PointerUrl, Raw), (ApprovalUrl, Json), (PackUrl, Raw) }, handler.Requests);
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AnOfflineCheckLeavesTheLastGoodPackAndOtherStateUntouched()
    {
        byte[] pack = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        string existingState = Path.Combine(_paths.DataRoot, "storage-baseline-example.json");
        File.WriteAllText(existingState, "existing baseline fixture");
        var offline = Updates(new FakeHttp(_ => throw new HttpRequestException("offline fixture")));

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await offline.CheckAsync(default)).Outcome);
        Assert.Equal(Compatible, Current(offline));
        Assert.Equal(CacheFrame(pack), File.ReadAllBytes(CacheFile));
        Assert.Equal("existing baseline fixture", File.ReadAllText(existingState));
        Assert.Equal(2, Directory.GetFiles(_paths.DataRoot).Length);
    }

    [Fact]
    public async Task ARepositoryWithoutAPublishedPointerKeepsTheBundledPack()
    {
        var handler = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var updates = Updates(handler);
        string? bundled = Current(updates);
        var result = await updates.CheckAsync(default);

        Assert.NotNull(bundled);
        Assert.Equal(StorageCatalogueUpdateOutcome.Current, result.Outcome);
        Assert.Equal(bundled, result.Revision);
        Assert.Equal((PointerUrl, Raw), Assert.Single(handler.Requests));
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Theory]
    [InlineData("{\"commit\":\"14C8E523C01992A1ED839EC0467A34FC1191B865\"}")]
    [InlineData("{\"commit\":\"14c8e523c01992a1ed839ec0467a34fc1191b865\",\"ref\":\"example\"}")]
    [InlineData("{\"commit\":\"14c8e523c01992a1ed839ec0467a34fc1191b865\",\"commit\":\"14c8e523c01992a1ed839ec0467a34fc1191b865\"}")]
    [InlineData("{\"commit\":\"main\"}")]
    public async Task AnInvalidPointerIsNeverFollowed(string pointer)
    {
        var handler = new FakeHttp(_ => Bytes(Encoding.UTF8.GetBytes(pointer)));
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal((PointerUrl, Raw), Assert.Single(handler.Requests));
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Theory]
    [InlineData("author")]
    [InlineData("committer")]
    [InlineData("sha")]
    [InlineData("list")]
    [InlineData("verified")]
    [InlineData("reason")]
    [InlineData("signature")]
    [InlineData("message")]
    [InlineData("payload")]
    public async Task AnInvalidApprovalDoesNotFetchTheCatalogue(string field)
    {
        byte[] pack = Pack(Compatible);
        var handler = ForPack(pack, field);
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal(new[] { (PointerUrl, Raw), (ApprovalUrl, Json) }, handler.Requests);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task ARedirectDoesNotAdvanceTheCheck()
    {
        var handler = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://example.invalid/storage.json") }
        });
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal((PointerUrl, Raw), Assert.Single(handler.Requests));
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task OversizedPointerWithoutAContentLengthStopsBeforeApproval()
    {
        var handler = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new UnknownLengthStream(new byte[8192]))
        });
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal((PointerUrl, Raw), Assert.Single(handler.Requests));
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AChangedByteAfterApprovalLeavesTheCacheEmpty()
    {
        byte[] pack = Pack(Compatible);
        var handler = ForPack(pack, served: [..pack, (byte)' ']);
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal((PackUrl, Raw), handler.Requests[^1]);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AnApprovedMalformedPackLeavesTheCacheEmpty()
    {
        byte[] pack = Encoding.UTF8.GetBytes("""{"format":1}""");
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Theory]
    [InlineData(Compatible)]
    [InlineData(Older)]
    public async Task SameOrOlderApprovedVersionsDoNotReplaceTheCache(string revision)
    {
        byte[] pack = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        byte[] alternative = [..Pack(revision), (byte)' '];

        var result = await Updates(ForPack(alternative)).CheckAsync(default);
        Assert.Equal(revision == Compatible ? StorageCatalogueUpdateOutcome.Current : StorageCatalogueUpdateOutcome.Unavailable,
            result.Outcome);
        Assert.Equal(Compatible, result.Revision);
        Assert.Equal(CacheFrame(pack), File.ReadAllBytes(CacheFile));
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AnUpdateCannotDropTheIdentityOfAnExistingPack()
    {
        byte[] pack = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        byte[] changed = Pack(Future, change: document =>
        {
            var variant = document["variants"]!.AsArray().First(node => (string?)node!["id"] == "v01")!;
            variant["product"] = "Another Desktop Tool";
        });
        Assert.NotNull(StorageInstallationCatalogue.Parse(changed));
        var updates = Updates(ForPack(changed));

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await updates.CheckAsync(default)).Outcome);
        Assert.Equal(Compatible, Current(updates));
        Assert.Equal(CacheFrame(pack), File.ReadAllBytes(CacheFile));
    }

    [Fact]
    public async Task AnApprovedPackCanNarrowDetectionConfidenceAndDateGuidance()
    {
        byte[] initial = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(initial)).CheckAsync(default)).Outcome);
        byte[] changed = Pack(Future, document =>
        {
            var rule = document["rules"]!.AsArray().Single(node =>
                (string?)node?["kind"] == "globalPackage" && (string?)node?["identity"] == "@openai/codex")!;
            rule["method"] = "Unknown";
            var evidence = document["evidence"]!.AsArray().Single(node => (string?)node!["kind"] == "RegistrationDate")!;
            evidence["events"] = JsonNode.Parse("""["registration"]""");
        });

        var updates = Updates(ForPack(changed));
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await updates.CheckAsync(default)).Outcome);
        Assert.Equal(CacheFrame(changed), File.ReadAllBytes(CacheFile));

        var discovery = new WindowsStorageDiscovery(new UpdatedPackReads(), updates.Current,
            new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var inventory = await discovery.ReadInstallationsAsync(default);
        var row = Assert.Single(inventory.Rows, installation => installation.VariantId == "v04");
        Assert.Equal("Unknown", row.Method);
        Assert.Equal(MethodEvidence.Unknown, row.Confidence);

        var state = new StorageBaseline
        {
            Step = StorageStep.AgentCheck,
            Environment = new([], [], Partial: false),
            Inventory = inventory,
            Agent = AgentChoice.Codex,
            Usage = new() { ["v04"] = ToolUse.InUse },
        };
        var grant = Assert.IsType<StorageReviewGrant>(StorageReview.Consent(state, confirmed: true).ReviewGrant);
        var registration = Assert.Single(grant.EvidenceGuide, guide => guide.Kind == "RegistrationDate");
        Assert.Equal("registration", Assert.Single(registration.Events));
    }

    [Fact]
    public async Task AnUnprotectedCacheIsNeverUsedOrReplaced()
    {
        File.WriteAllBytes(CacheFile, CacheFrame(Pack(Compatible)));
        byte[] old = File.ReadAllBytes(CacheFile);
        var handler = ForPack(Pack(Future));
        var updates = Updates(handler, entry => NoFollow.Query(entry).Attributes.HasFlag(FileAttributes.Directory));

        Assert.NotEqual(Compatible, Current(updates));
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await updates.CheckAsync(default)).Outcome);
        Assert.Empty(handler.Requests);
        Assert.Equal(old, File.ReadAllBytes(CacheFile));
    }

    [Fact]
    public async Task ACorruptedCacheFallsBackWithoutForgettingItsRollbackGuard()
    {
        byte[] old = [.. SHA256.HashData(Pack(Compatible)), .. Pack(Future)];
        File.WriteAllBytes(CacheFile, old);
        var handler = ForPack(Pack(Compatible));
        var updates = Updates(handler);

        Assert.NotEqual(Future, Current(updates));
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await updates.CheckAsync(default)).Outcome);
        Assert.Empty(handler.Requests);
        Assert.Equal(old, File.ReadAllBytes(CacheFile));
    }

    [Fact]
    public async Task ANewerVerifiedPackReplacesACacheTheParserCanNoLongerRead()
    {
        byte[] unreadable = Pack(Compatible, document => document.Remove("evidence"));
        Assert.Null(StorageInstallationCatalogue.Parse(unreadable));
        File.WriteAllBytes(CacheFile, CacheFrame(unreadable));
        byte[] replacement = Pack(Future);
        var updates = Updates(ForPack(replacement));
        Assert.NotEqual(Compatible, Current(updates));

        var result = await updates.CheckAsync(default);

        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, result.Outcome);
        Assert.Equal(Future, Current(updates));
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task ACacheLinkIsNeverUsedOrReplaced()
    {
        string outside = Path.Combine(_root, "fixture-outside");
        Directory.CreateDirectory(outside);
        string marker = Path.Combine(outside, "marker");
        File.WriteAllText(marker, "fixture");
        Links.Junction(CacheFile, outside);
        try
        {
            var handler = ForPack(Pack(Future));
            var updates = Updates(handler);
            Assert.NotNull(Current(updates));
            Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await updates.CheckAsync(default)).Outcome);
            Assert.Empty(handler.Requests);
            Assert.Equal("fixture", File.ReadAllText(marker));
        }
        finally { Links.DeleteLinkOnly(CacheFile); }
    }

    [Fact]
    public async Task AnInterruptedPromotionPreservesThePreviousFileAndLeavesNoTemporaryFile()
    {
        byte[] existing = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(existing)).CheckAsync(default)).Outcome);
        using var hold = File.Open(CacheFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(ForPack(Pack(Future))).CheckAsync(default)).Outcome);
        Assert.Equal(CacheFrame(existing), File.ReadAllBytes(CacheFile));
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task ACheckFinishingLaterCannotRollBackAConcurrentUpdate()
    {
        byte[] older = Pack(Compatible);
        byte[] newer = Pack(Future);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var background = ForPack(older, beforePack: async token =>
        {
            started.SetResult();
            await release.Task.WaitAsync(token);
        });

        Task<StorageCatalogueUpdateResult> late = Updates(background).CheckAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(newer)).CheckAsync(default)).Outcome);
        }
        finally { release.SetResult(); }

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await late).Outcome);
        Assert.Equal(CacheFrame(newer), File.ReadAllBytes(CacheFile));
    }

    [Fact]
    public async Task ACancelledCheckDoesNotContactGitHub()
    {
        var handler = ForPack(Pack(Compatible));
        var cancelled = new CancellationToken(canceled: true);
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(cancelled)).Outcome);
        Assert.Empty(handler.Requests);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task CancellingWhileDownloadingLeavesTheCacheEmpty()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = ForPack(Pack(Compatible), beforePack: token =>
        {
            cancellation.Cancel();
            return Task.FromCanceled(token);
        });

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(cancellation.Token)).Outcome);
        Assert.Equal((PackUrl, Raw), handler.Requests[^1]);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    private StorageCatalogueUpdates Updates(FakeHttp handler, Func<SafeFileHandle, bool>? protectedEntry = null) =>
        new(_paths, () => handler, protectedEntry ?? (_ => true));

    private static string? Current(StorageCatalogueUpdates updates) => updates.Current(new StorageDiscoveryBudget(default))?.Revision;

    private static byte[] CacheFrame(byte[] pack) => [.. SHA256.HashData(pack), .. pack];

    private static byte[] Pack(string revision, Action<JsonObject>? change = null)
    {
        var document = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            StorageInstallationCatalogue.RelativePath)))!.AsObject();
        document["revision"] = revision;
        change?.Invoke(document);
        return Encoding.UTF8.GetBytes(document.ToJsonString());
    }

    private static FakeHttp ForPack(byte[] approved, string? invalid = null, byte[]? served = null,
        Func<CancellationToken, Task>? beforePack = null)
    {
        string digest = Convert.ToHexStringLower(SHA256.HashData(approved));
        string message = "Approve AI Dev Companion storage knowledge " + digest;
        string payload = "tree 4b825dc642cb6eb9a060e54bf8d69288fbee4904\n" +
            "author Example Approver <> 1765700000 +0000\n" +
            "committer Example Approver <> 1765700000 +0000\n\n" + message + "\n";
        var commit = new JsonObject
        {
            ["sha"] = invalid == "sha" ? new string('b', 40) : Sha,
            ["author"] = new JsonObject { ["id"] = invalid == "author" ? 1001 : 192402368 },
            ["committer"] = new JsonObject { ["id"] = invalid == "committer" ? 1002 : 192402368 },
            ["commit"] = new JsonObject
            {
                ["message"] = invalid == "message" ? message + "\nMore text" : message,
                ["verification"] = new JsonObject
                {
                    ["verified"] = invalid != "verified",
                    ["reason"] = invalid == "reason" ? "expired_key" : "valid",
                    ["signature"] = invalid == "signature"
                        ? "-----BEGIN SSH SIGNATURE-----\nZmljdHVyZQ==\n-----END SSH SIGNATURE-----\n"
                        : "-----BEGIN PGP SIGNATURE-----\n\nZmljdHVyZQ==\n-----END PGP SIGNATURE-----\n",
                    ["payload"] = invalid == "payload" ? payload.Replace(digest, new string('a', 64), StringComparison.Ordinal) : payload,
                },
            },
        };
        var response = new JsonArray(commit);
        if (invalid == "list") response.Add(commit.DeepClone());
        return new FakeHttp(url => url switch
        {
            PointerUrl => Bytes(Encoding.UTF8.GetBytes("{\"commit\":\"" + Sha + "\"}")),
            ApprovalUrl => Bytes(Encoding.UTF8.GetBytes(response.ToJsonString())),
            PackUrl => Bytes(served ?? approved),
            _ => throw new InvalidOperationException("Unexpected URL"),
        }, beforePack);
    }

    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private sealed class UpdatedPackReads : IStorageDiscoveryReads
    {
        public IEnumerable<DriveFact> FixedDrives(StorageDiscoveryBudget budget) => [];
        public IEnumerable<LinuxRegistration> WslRegistrations(StorageDiscoveryBudget budget) => [];
        public IEnumerable<UninstallRegistration> UninstallEntries(IReadOnlySet<string> selectedNames, StorageDiscoveryBudget budget) =>
            [new("Antigravity IDE", "Google", @"Q:\ExampleApps\Antigravity", "20250512")];
        public IEnumerable<PackagedRegistration> RegisteredPackages(string family, StorageDiscoveryBudget budget) => [];
        public IEnumerable<string> NpmPrefixes(StorageDiscoveryBudget budget) => [@"Q:\ExampleTools"];
        public string? KnownFolder(string key) => null;

        public StorageDiscoveryFile? FileAt(string path, StorageDiscoveryBudget budget, int maxBytes = 0) => path switch
        {
            @"Q:\ExampleTools\node_modules\@openai\codex\package.json" =>
                new(null, Encoding.UTF8.GetBytes("""{"name":"@openai/codex","bin":{"codex":"bin/codex.js"}}""")),
            @"Q:\ExampleTools\node_modules\@openai\codex\bin\codex.js" => new(new DateOnly(2025, 5, 12)),
            @"Q:\ExampleApps\Antigravity\Antigravity IDE.exe" => new(new DateOnly(2025, 5, 12)),
            _ => null
        };
    }

    private sealed class FakeHttp(Func<string, HttpResponseMessage> reply, Func<CancellationToken, Task>? beforePack = null) : HttpMessageHandler
    {
        public List<(string Url, string Accept)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.False(request.Headers.Contains("Referer"));
            var uri = Assert.IsType<Uri>(request.RequestUri);
            Requests.Add((uri.AbsoluteUri, Assert.IsType<string>(Assert.Single(request.Headers.Accept).MediaType)));
            if (uri.AbsoluteUri == PackUrl && beforePack is not null) await beforePack(token);
            return reply(uri.AbsoluteUri);
        }
    }

    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
