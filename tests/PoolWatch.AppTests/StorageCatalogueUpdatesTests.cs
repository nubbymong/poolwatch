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
    private const string MemoryPointer = Repo + "/contents/knowledge/memory/approved.json?ref=main";
    private const string MemoryPackUrl = Repo + "/contents/knowledge/memory/snapshot.json?ref=" + Sha;
    private const string Raw = "application/vnd.github.raw+json";
    private const string Json = "application/vnd.github+json";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-storage-packs-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public StorageCatalogueUpdatesTests() =>
        _paths = new AppPaths(Path.Combine(_root, "data"), outDir: null, secure: false);

    private string CacheFile => Path.Combine(_paths.DataRoot, StorageCatalogueUpdates.CacheName);
    private string MemoryFile => Path.Combine(_paths.DataRoot, "memory-knowledge.pack");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task KnowledgeChannelsCheckIndependentlyAndReopenOffline()
    {
        var when = new DateTimeOffset(2037, 3, 15, 12, 0, 0, TimeSpan.Zero);
        byte[] snapshot = MemoryPack(Compatible);
        var storage = ForPack(Pack(Future), invalid: "author");
        var memory = ForPack(snapshot, memory: true);
        var responses = new Queue<FakeHttp>([storage, memory]);
        var updates = new KnowledgeUpdates(_paths, () => responses.Dequeue(), _ => true, () => when);
        string proof = Path.Combine(_paths.DataRoot, "saved-example.json");
        File.WriteAllText(proof, "saved");

        Assert.NotNull(updates.ReadStatus(KnowledgeKind.Storage).Revision);
        Assert.Null(updates.ReadStatus(KnowledgeKind.Memory).LastSuccessfulCheckUtc);
        Assert.Empty(storage.Requests);
        Assert.Empty(memory.Requests);

        Assert.Equal(KnowledgeOutcome.Unavailable, (await updates.CheckAsync(KnowledgeKind.Storage, default)).Outcome);
        Assert.False(File.Exists(CacheFile));
        var accepted = await updates.CheckAsync(KnowledgeKind.Memory, default);
        Assert.Equal(new KnowledgeStatus(Compatible, when, KnowledgeOutcome.Installed), accepted);
        Assert.Equal((MemoryPointer, Raw), memory.Requests[0]);
        Assert.Equal((ApprovalUrl, Json), memory.Requests[1]);
        Assert.Equal((MemoryPackUrl, Raw), memory.Requests[2]);
        Assert.Equal("example-memory-issue", Assert.Single(updates.MemoryKnowledge().Entries).Id);
        Assert.Equal(snapshot, File.ReadAllBytes(MemoryFile)[^snapshot.Length..]);
        Assert.Equal("saved", File.ReadAllText(proof));

        var offline = new FakeHttp(_ => throw new HttpRequestException("offline example"));
        var reopened = Knowledge(offline);
        Assert.Equal(Compatible, reopened.MemoryKnowledge().Revision);
        Assert.Empty(offline.Requests);
        Assert.Equal(when, reopened.ReadStatus(KnowledgeKind.Memory).LastSuccessfulCheckUtc);
        Assert.Equal(new KnowledgeStatus(Compatible, when, KnowledgeOutcome.Unavailable),
            await reopened.CheckAsync(KnowledgeKind.Memory, default));
        Assert.Null(reopened.ReadStatus(KnowledgeKind.Storage).LastSuccessfulCheckUtc);
    }

    [Theory]
    [InlineData("storage approval")]
    [InlineData("storage body")]
    [InlineData("digest mismatch")]
    [InlineData("same revision with different bytes")]
    [InlineData("replay")]
    public async Task MemoryRejectsInvalidApprovalBodyAndReplay(string invalid)
    {
        await Knowledge(ForPack(MemoryPack(Compatible), memory: true)).CheckAsync(KnowledgeKind.Memory, default);
        byte[] accepted = File.ReadAllBytes(MemoryFile);
        byte[] candidate = MemoryPack(invalid == "replay" ? Older : Future);
        if (invalid == "same revision with different bytes") candidate = [.. MemoryPack(Compatible), (byte)' '];
        var handler = ForPack(invalid == "storage body" ? Pack(Future) : candidate, memory: true,
            storageApproval: invalid == "storage approval",
            served: invalid == "digest mismatch" ? MemoryPack(Compatible) : null);
        var rejected = await Knowledge(handler).CheckAsync(KnowledgeKind.Memory, default);

        Assert.Equal(KnowledgeOutcome.Unavailable, rejected.Outcome);
        Assert.Equal(Compatible, rejected.Revision);
        Assert.Equal(accepted, File.ReadAllBytes(MemoryFile));
        if (invalid == "storage approval") Assert.DoesNotContain((MemoryPackUrl, Raw), handler.Requests);
    }

    [Fact]
    public async Task AnInvalidMemoryApprovalDoesNotBlockStorageAndTheSameMemoryBytesAreCurrent()
    {
        byte[] approved = MemoryPack(Compatible);
        var responses = new Queue<FakeHttp>([
            ForPack(approved, invalid: "committer", memory: true),
            ForPack(Pack(Future)),
            ForPack(approved, memory: true),
            ForPack(approved, memory: true),
        ]);
        var updates = new KnowledgeUpdates(_paths, () => responses.Dequeue(), _ => true, () => DateTimeOffset.UtcNow);
        Assert.Equal(KnowledgeOutcome.Unavailable, (await updates.CheckAsync(KnowledgeKind.Memory, default)).Outcome);
        Assert.Null(updates.ReadStatus(KnowledgeKind.Memory).LastSuccessfulCheckUtc);
        Assert.Equal(KnowledgeOutcome.Installed, (await updates.CheckAsync(KnowledgeKind.Storage, default)).Outcome);
        Assert.Equal(Future, updates.ReadStatus(KnowledgeKind.Storage).Revision);
        Assert.Equal(KnowledgeOutcome.Installed, (await updates.CheckAsync(KnowledgeKind.Memory, default)).Outcome);
        var snapshot = updates.MemoryKnowledge();
        Assert.Equal(KnowledgeOutcome.Current, (await updates.CheckAsync(KnowledgeKind.Memory, default)).Outcome);
        Assert.Same(snapshot, updates.MemoryKnowledge());
        Assert.Equal(KnowledgeOutcome.Installed, updates.ReadStatus(KnowledgeKind.Storage).Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DamagedMemoryCacheFallsBackAndOnlyAnIntactFloorAllowsRecovery(bool header)
    {
        await Knowledge(ForPack(MemoryPack(Compatible), memory: true)).CheckAsync(KnowledgeKind.Memory, default);
        byte[] damaged = File.ReadAllBytes(MemoryFile);
        damaged[header ? 0 : damaged.Length - 1] ^= 1;
        File.WriteAllBytes(MemoryFile, damaged);
        var stale = Knowledge(ForPack(MemoryPack(Compatible), memory: true));
        Assert.Equal(PoolWatch.Core.Knowledge.KnowledgeBase.Embedded().Revision, stale.MemoryKnowledge().Revision);
        Assert.Equal(KnowledgeOutcome.Unavailable, (await stale.CheckAsync(KnowledgeKind.Memory, default)).Outcome);
        Assert.Equal(damaged, File.ReadAllBytes(MemoryFile));
        var newer = Knowledge(ForPack(MemoryPack(Future), memory: true));
        var recovered = await newer.CheckAsync(KnowledgeKind.Memory, default);
        Assert.Equal(header ? KnowledgeOutcome.Unavailable : KnowledgeOutcome.Installed, recovered.Outcome);
    }

    [Fact]
    public async Task CancellationAndAnInterruptedMemoryWritePreserveThePreviousSnapshot()
    {
        await Knowledge(ForPack(MemoryPack(Compatible), memory: true)).CheckAsync(KnowledgeKind.Memory, default);
        byte[] accepted = File.ReadAllBytes(MemoryFile);
        using var stop = new CancellationTokenSource();
        var cancelling = ForPack(MemoryPack(Future), memory: true, beforePack: _ =>
        {
            stop.Cancel();
            return Task.CompletedTask;
        });
        Assert.Equal(KnowledgeOutcome.Cancelled, (await Knowledge(cancelling).CheckAsync(KnowledgeKind.Memory, stop.Token)).Outcome);
        Assert.Equal(accepted, File.ReadAllBytes(MemoryFile));
        var interrupted = Knowledge(ForPack(MemoryPack(Future), memory: true), entry =>
            NoFollow.FinalPath(entry)?.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) != true);
        Assert.Equal(KnowledgeOutcome.Unavailable, (await interrupted.CheckAsync(KnowledgeKind.Memory, default)).Outcome);
        Assert.Equal(accepted, File.ReadAllBytes(MemoryFile));
        Assert.Empty(Directory.GetFiles(_paths.DataRoot, "*.tmp"));
    }

    private KnowledgeUpdates Knowledge(FakeHttp handler, Func<SafeFileHandle, bool>? protectedEntry = null) =>
        new(_paths, () => handler, protectedEntry ?? (_ => true), () => DateTimeOffset.UtcNow);

    private static byte[] MemoryPack(string revision) => Encoding.UTF8.GetBytes("""
        {
          "schemaVersion": 1, "revision": "REVISION", "issues": [{
            "format": 1,
            "id": "example-memory-issue",
            "title": "An example issue",
            "explanation": "What happened.",
            "workaround": "What helps.",
            "evidence": [{ "tagGrowth": { "tags": ["Eg01"], "name": "example records", "minMBPerHour": 10 } }],
            "links": [{ "title": "Example report", "url": "https://github.com/example/repository" }]
          }]
        }
        """.Replace("REVISION", revision, StringComparison.Ordinal));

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
        AssertSavedPack(pack);
        Assert.Equal(new[] { (PointerUrl, Raw), (ApprovalUrl, Json), (PackUrl, Raw) }, handler.Requests);
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AnOfflineCheckLeavesTheLastGoodPackAndOtherStateUntouched()
    {
        byte[] pack = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        byte[] held = File.ReadAllBytes(CacheFile);
        string existingState = Path.Combine(_paths.DataRoot, "storage-baseline-example.json");
        File.WriteAllText(existingState, "existing baseline fixture");
        var offline = Updates(new FakeHttp(_ => throw new HttpRequestException("offline fixture")));

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await offline.CheckAsync(default)).Outcome);
        Assert.Equal(Compatible, Current(offline));
        Assert.Equal(held, File.ReadAllBytes(CacheFile));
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

    [Theory]
    [InlineData("committer")]
    [InlineData("web-flow")]
    public async Task AnOwnerAuthoredCommitWithADifferentCommitterCannotApproveAnUpdate(string committer)
    {
        var handler = ForPack(Pack(Compatible), committer);

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal(new[] { (PointerUrl, Raw), (ApprovalUrl, Json) }, handler.Requests);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task PointerErrorsKeepTheLastGoodPack(HttpStatusCode status)
    {
        byte[] pack = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        byte[] held = File.ReadAllBytes(CacheFile);
        var handler = new FakeHttp(_ => new HttpResponseMessage(status));
        var updates = Updates(handler);

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await updates.CheckAsync(default)).Outcome);
        Assert.Equal((PointerUrl, Raw), Assert.Single(handler.Requests));
        Assert.Equal(Compatible, Current(updates));
        Assert.Equal(held, File.ReadAllBytes(CacheFile));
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

    [Theory]
    [InlineData(ApprovalUrl, 64 * 1024)]
    [InlineData(PackUrl, 128 * 1024)]
    public async Task AnOversizedDeclaredBodyIsRejectedEvenWhenTheActualBodyWouldFit(string endpoint, int limit)
    {
        var handler = ForPack(Pack(Compatible), content: (url, bytes) =>
        {
            var body = new ByteArrayContent(bytes);
            if (url == endpoint) body.Headers.ContentLength = limit + 1;
            return body;
        });

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal(endpoint, handler.Requests[^1].Url);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Theory]
    [InlineData(ApprovalUrl, 64 * 1024, 0)]
    [InlineData(ApprovalUrl, 64 * 1024, 1)]
    [InlineData(PackUrl, 128 * 1024, 0)]
    [InlineData(PackUrl, 128 * 1024, 1)]
    public async Task AnUndeclaredResponseLengthIsBoundedByTheBytesRead(string endpoint, int limit, int extra)
    {
        byte[] pack = Pack(Compatible);
        if (endpoint == PackUrl) pack = PadBody(pack, limit + extra);
        var handler = ForPack(pack, content: (url, bytes) => url == endpoint
            ? new StreamContent(new UnknownLengthStream(url == ApprovalUrl ? PadBody(bytes, limit + extra) : bytes))
            : new ByteArrayContent(bytes));
        var updates = Updates(handler);

        var result = await updates.CheckAsync(default);

        if (extra == 0)
        {
            Assert.Equal(StorageCatalogueUpdateOutcome.Installed, result.Outcome);
            Assert.Equal(Compatible, Current(updates));
        }
        else
        {
            Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, result.Outcome);
            Assert.Equal(endpoint, handler.Requests[^1].Url);
            Assert.Empty(Directory.GetFiles(_paths.DataRoot));
        }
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
        byte[] held = File.ReadAllBytes(CacheFile);
        byte[] alternative = [..Pack(revision), (byte)' '];

        var result = await Updates(ForPack(alternative)).CheckAsync(default);
        Assert.Equal(revision == Compatible ? StorageCatalogueUpdateOutcome.Current : StorageCatalogueUpdateOutcome.Unavailable,
            result.Outcome);
        Assert.Equal(Compatible, result.Revision);
        Assert.Equal(held, File.ReadAllBytes(CacheFile));
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AnApprovedPackCanCarryOptionalMetadata()
    {
        byte[] pack = Pack(Compatible, document =>
            document["metadata"] = JsonNode.Parse("""{"publishedBy":{"team":"Example Team"},"labels":["example"]}"""));
        var updates = Updates(ForPack(pack));

        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await updates.CheckAsync(default)).Outcome);
        Assert.Equal(Compatible, Current(updates));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MetadataDoesNotMakeUnknownCatalogueOrRuleFieldsValid(bool insideRule)
    {
        byte[] pack = Pack(Compatible, document =>
        {
            document["metadata"] = new JsonObject();
            var settings = insideRule ? document["rules"]![0]!.AsObject() : document;
            settings["newReaderOption"] = true;
        });

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task MetadataMustBeAnObjectWhenPresent()
    {
        byte[] pack = Pack(Compatible, document => document["metadata"] = "Example text");

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        Assert.Empty(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AnUpdateCannotDropTheIdentityOfAnExistingPack()
    {
        byte[] pack = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        byte[] held = File.ReadAllBytes(CacheFile);
        byte[] changed = Pack(Future, change: document =>
        {
            var variant = document["variants"]!.AsArray().First(node => (string?)node!["id"] == "v01")!;
            variant["product"] = "Another Desktop Tool";
        });
        Assert.NotNull(StorageInstallationCatalogue.Parse(changed));
        var updates = Updates(ForPack(changed));

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await updates.CheckAsync(default)).Outcome);
        Assert.Equal(Compatible, Current(updates));
        Assert.Equal(held, File.ReadAllBytes(CacheFile));
    }

    [Fact]
    public async Task AnApprovedPackCanNarrowDetectionConfidenceWithoutSharingWeakerClues()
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
        AssertSavedPack(changed);

        var discovery = new WindowsStorageDiscovery(new UpdatedPackReads(), updates.Current,
            new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var inventory = await discovery.ReadInstallationsAsync(default);
        var row = Assert.Single(inventory.Rows, installation => installation.VariantId == "v04");
        Assert.Equal("Unknown", row.Method);
        Assert.Equal(MethodEvidence.Unknown, row.Confidence);
        Assert.Contains(row.Evidence, fact => fact.Kind == "GlobalPackage");

        var state = new StorageBaseline
        {
            Step = StorageStep.AgentCheck,
            Environment = new([], [], Partial: false),
            Inventory = inventory,
            Agent = AgentChoice.Codex,
            Usage = new() { ["v04"] = ToolUse.InUse },
        };
        var consent = StorageReview.Consent(state, confirmed: true);
        var grant = Assert.IsType<StorageReviewGrant>(consent.ReviewGrant);
        Assert.Empty(grant.EvidenceGuide);
        string prompt = StorageReview.BuildPrompt(consent);
        Assert.DoesNotContain("RegistrationDate", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("GlobalPackage", prompt[(prompt.LastIndexOf('\n') + 1)..], StringComparison.Ordinal);
        var previewed = StorageReview.MarkPreviewed(consent, consent.RequestId);
        string local = System.Text.Json.JsonSerializer.Serialize(new
        {
            version = 2,
            requestId = previewed.RequestId,
            findings = inventory.Rows.Select(item => new { id = item.Id, method = "Unknown", basis = "None" }),
        });
        Assert.True(StorageReview.TryRead(previewed, local, out _, out var error), error);
        string fabricated = local.Replace($"\"id\":\"{row.Id}\",\"method\":\"Unknown\",\"basis\":\"None\"",
            $"\"id\":\"{row.Id}\",\"method\":\"npm\",\"basis\":\"GlobalPackage\"", StringComparison.Ordinal);
        Assert.False(StorageReview.TryRead(previewed, fabricated, out _, out _));
    }

    [Fact]
    public async Task AnUnprotectedCacheIsNeverUsedOrReplaced()
    {
        File.WriteAllBytes(CacheFile, LegacyFrame(Pack(Compatible)));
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
        File.WriteAllBytes(CacheFile, LegacyFrame(unreadable));
        byte[] replacement = Pack(Future);
        var updates = Updates(ForPack(replacement));
        Assert.NotEqual(Compatible, Current(updates));

        var result = await updates.CheckAsync(default);

        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, result.Outcome);
        Assert.Equal(Future, Current(updates));
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task AnUnreadableLegacyFrameStillPreventsReuseOfItsRevision()
    {
        byte[] unreadable = LegacyFrame(Pack(Compatible, document => document.Remove("evidence")));
        File.WriteAllBytes(CacheFile, unreadable);
        var handler = ForPack(Pack(Compatible));

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Equal((PackUrl, Raw), handler.Requests[^1]);
        Assert.Equal(unreadable, File.ReadAllBytes(CacheFile));
    }

    [Fact]
    public async Task ACacheOlderThanTheBundledPackCanBeReplacedByANewerApproval()
    {
        File.WriteAllBytes(CacheFile, LegacyFrame(Pack(Older)));
        var updates = Updates(ForPack(Pack(Compatible)));
        Assert.NotEqual(Older, Current(updates));

        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await updates.CheckAsync(default)).Outcome);
        Assert.Equal(Compatible, Current(updates));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADamagedCacheBodyOnlyYieldsToARevisionAboveItsAcceptedFloor(bool oversized)
    {
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed,
            (await Updates(ForPack(Pack(Compatible))).CheckAsync(default)).Outcome);
        byte[] damaged = File.ReadAllBytes(CacheFile);
        if (oversized) damaged = [.. damaged, .. new byte[128 * 1024]];
        else damaged[^1] = 0;
        File.WriteAllBytes(CacheFile, damaged);

        foreach (string rejected in new[] { "2037-03-15.2", Compatible })
        {
            var handler = ForPack(Pack(rejected));
            var updates = Updates(handler);
            Assert.NotEqual(Compatible, Current(updates));
            Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await updates.CheckAsync(default)).Outcome);
            Assert.Equal((PackUrl, Raw), handler.Requests[^1]);
            Assert.Equal(damaged, File.ReadAllBytes(CacheFile));
        }

        var recovery = Updates(ForPack(Pack(Future)));
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await recovery.CheckAsync(default)).Outcome);
        Assert.Equal(Future, Current(recovery));
        Assert.Single(Directory.GetFiles(_paths.DataRoot));
    }

    [Fact]
    public async Task ARepairedCacheRestoresTheConfirmedCheckpointForADownloadedVariant()
    {
        const string account = "Example Storage Account";
        const string variant = "v31";
        var first = Updates(ForPack(Pack(Compatible, AddVariant)));
        string? bundled = Current(first);
        Assert.NotNull(bundled);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await first.CheckAsync(default)).Outcome);
        var installed = Assert.IsType<StorageInstallationCatalogue>(first.Current(new(default)));
        Assert.Equal(Compatible, installed.Revision);

        var clue = new TimelineFact("TargetCreated", new DateOnly(2025, 8, 8));
        var review = new StorageBaseline
        {
            Step = StorageStep.Review,
            Environment = new([], [], Partial: false),
            Inventory = new([new("i001", variant, "Example Tool", "Command line", "npm", "Q:", MethodEvidence.Likely,
                [new("GlobalPackage", null), clue])], Partial: false) { Knowledge = installed.Knowledge },
            Usage = new() { [variant] = ToolUse.InUse }
        };
        var confirmed = StorageReview.Confirm(review, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(StorageStep.Confirmed, confirmed.Step);
        var store = new StorageStore(_paths, account, first.Current);
        Assert.True(store.Save(confirmed));
        string checkpoint = Assert.IsType<string>(store.FilePath);
        byte[] original = File.ReadAllBytes(checkpoint);

        byte[] damaged = File.ReadAllBytes(CacheFile);
        damaged[^1] = 0;
        File.WriteAllBytes(CacheFile, damaged);

        var handler = ForPack(Pack(Future, AddVariant));
        var repair = Updates(handler);
        Assert.Equal(bundled, Current(repair));
        var fallbackStore = new StorageStore(_paths, account, repair.Current);
        Assert.Equal(StorageStep.Welcome, fallbackStore.Load().Step);
        Assert.True(fallbackStore.LoadFailed);
        Assert.Empty(handler.Requests);

        var update = await repair.CheckAsync(default);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, update.Outcome);
        Assert.Equal(Future, update.Revision);
        var reopened = new StorageStore(_paths, account, repair.Current);
        var restored = reopened.Load();

        Assert.False(reopened.LoadFailed);
        Assert.Equal(StorageStep.Confirmed, restored.Step);
        Assert.Equal(confirmed.ConfirmedUtc, restored.ConfirmedUtc);
        Assert.Equal(ToolUse.InUse, restored.Usage[variant]);
        var row = Assert.Single(restored.Inventory!.Rows);
        Assert.Equal(variant, row.VariantId);
        Assert.Contains(clue, row.Evidence);
        Assert.Equal(original, File.ReadAllBytes(checkpoint));
        Assert.False(File.Exists(checkpoint + ".previous"));

        static void AddVariant(JsonObject document)
        {
            document["variants"]!.AsArray().Add(JsonNode.Parse("""
                {"id":"v31","brand":"Example","product":"Example Tool","label":"Command line"}
                """));
            document["rules"]!.AsArray().Add(JsonNode.Parse("""
                {"kind":"globalPackage","variant":"v31","identity":"example-tool","method":"npm","command":"example-tool",
                 "sources":["https://example.invalid/install"]}
                """));
        }
    }

    [Fact]
    public async Task ACacheWithAnInvalidHeaderCannotBeReplaced()
    {
        byte[] pack = Pack(Compatible);
        Assert.Equal(StorageCatalogueUpdateOutcome.Installed, (await Updates(ForPack(pack)).CheckAsync(default)).Outcome);
        byte[] damaged = File.ReadAllBytes(CacheFile);
        damaged[damaged.Length - pack.Length - 1] ^= 1;
        File.WriteAllBytes(CacheFile, damaged);
        var handler = ForPack(Pack(Future));

        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(handler).CheckAsync(default)).Outcome);
        Assert.Empty(handler.Requests);
        Assert.Equal(damaged, File.ReadAllBytes(CacheFile));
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
        byte[] held = File.ReadAllBytes(CacheFile);
        using var hold = File.Open(CacheFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Equal(StorageCatalogueUpdateOutcome.Unavailable, (await Updates(ForPack(Pack(Future))).CheckAsync(default)).Outcome);
        Assert.Equal(held, File.ReadAllBytes(CacheFile));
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
        AssertSavedPack(newer);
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

    private void AssertSavedPack(byte[] pack)
    {
        byte[] frame = File.ReadAllBytes(CacheFile);
        Assert.Equal(pack, frame[^pack.Length..]);
    }

    private static byte[] LegacyFrame(byte[] pack) => [.. SHA256.HashData(pack), .. pack];

    private static byte[] Pack(string revision, Action<JsonObject>? change = null)
    {
        var document = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            StorageInstallationCatalogue.RelativePath)))!.AsObject();
        document["revision"] = revision;
        change?.Invoke(document);
        return Encoding.UTF8.GetBytes(document.ToJsonString());
    }

    private static FakeHttp ForPack(byte[] approved, string? invalid = null, byte[]? served = null,
        Func<CancellationToken, Task>? beforePack = null, Func<string, byte[], HttpContent>? content = null,
        bool memory = false, bool storageApproval = false)
    {
        string digest = Convert.ToHexStringLower(SHA256.HashData(approved));
        string message = (memory && !storageApproval ? "Approve AI Dev Companion memory knowledge " :
            "Approve AI Dev Companion storage knowledge ") + digest;
        var response = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "StorageCommitFixture.json")))!.AsArray();
        var entry = response[0]!.AsObject();
        var commit = entry["commit"]!.AsObject();
        var verification = commit["verification"]!.AsObject();
        entry["sha"] = Sha;
        commit["message"] = message;
        string payload = verification["payload"]!.GetValue<string>().Replace("CASE_MESSAGE", message, StringComparison.Ordinal);
        verification["payload"] = payload;

        switch (invalid)
        {
            case "author": entry["author"]!["id"] = 1001; break;
            case "committer": entry["committer"]!["id"] = 1002; break;
            case "web-flow":
                entry["committer"]!["id"] = 1003;
                verification["payload"] = payload.Replace("committer Example Author <>",
                    "committer Example Web Flow <>", StringComparison.Ordinal);
                break;
            case "sha": entry["sha"] = new string('b', 40); break;
            case "list": response.Add(entry.DeepClone()); break;
            case "verified": verification["verified"] = false; break;
            case "reason": verification["reason"] = "expired_key"; break;
            case "signature":
                verification["signature"] = "-----BEGIN SSH SIGNATURE-----\nZmljdHVyZQ==\n-----END SSH SIGNATURE-----\n";
                break;
            case "message": commit["message"] = message + "\nMore text"; break;
            case "payload": verification["payload"] = payload.Replace(digest, new string('a', 64), StringComparison.Ordinal); break;
        }
        return new FakeHttp(url =>
        {
            byte[] body = url switch
            {
                PointerUrl when !memory => Encoding.UTF8.GetBytes("{\"commit\":\"" + Sha + "\"}"),
                MemoryPointer when memory => Encoding.UTF8.GetBytes("{\"commit\":\"" + Sha + "\"}"),
                ApprovalUrl => Encoding.UTF8.GetBytes(response.ToJsonString()),
                PackUrl when !memory => served ?? approved,
                MemoryPackUrl when memory => served ?? approved,
                _ => throw new InvalidOperationException("Unexpected URL"),
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content?.Invoke(url, body) ?? new ByteArrayContent(body),
            };
        }, beforePack);
    }

    private static byte[] PadBody(byte[] bytes, int length)
    {
        byte[] padded = new byte[length];
        bytes.CopyTo(padded, 0);
        padded.AsSpan(bytes.Length).Fill((byte)' ');
        return padded;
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
            if ((uri.AbsoluteUri is PackUrl or MemoryPackUrl) && beforePack is not null) await beforePack(token);
            return reply(uri.AbsoluteUri);
        }
    }

    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
