using System.Net;
using System.Text;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using PoolWatch.Core.Updates;
using PoolWatch.Engine;
using static PoolWatch.Tests.PropertyInputs;

namespace PoolWatch.AppTests;

/// <summary>
/// Property tests (FsCheck) of the update check, which reads an answer from the network while PoolWatch runs as
/// administrator. GitHub is a fake handler here, so no test reaches the network. Whatever the answer holds, a check ends
/// with an outcome, and an update is offered only for a stable release newer than the one running, with that release's
/// own page.
/// </summary>
public sealed class UpdateCheckPropertyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-update-props-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;
    private readonly Log _log;
    private static readonly DateTime Now = new(2026, 10, 28, 9, 0, 0, DateTimeKind.Utc);
    private static readonly SemVersion Running = new(1, 2, 3);
    private static readonly string[] ReleasePaths =
    [
        "https://github.com/nubbymong/poolwatch/releases/",
        "https://github.com/nubbymong/ai-dev-companion/releases/",
    ];

    public UpdateCheckPropertyTests()
    {
        _paths = new AppPaths(Path.Combine(_root, "data"), null, secure: false);
        _log = new Log(Path.Combine(_root, "data", "test.log"));
    }

    public void Dispose()
    {
        _log.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    /// <summary>
    /// GitHub giving the same answer each time it is asked, with its length stated, or without (as a chunked answer is), so
    /// that the check reads it until it ends or passes the limit.
    /// </summary>
    private sealed class OneAnswer(byte[] body, bool statesLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = statesLength ? new ByteArrayContent(body) : new StreamContent(new NoLength(body)),
            });
    }

    /// <summary>A body that does not say how long it is.</summary>
    private sealed class NoLength(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    /// <summary>One check with a new UpdateCheck (nothing known from before), on a thread-pool thread, as its timer runs it.</summary>
    private (UpdateResult Result, UpdateRelease? Available) Ask(byte[] body, bool statesLength = true)
    {
        using var check = new UpdateCheck(_paths, _log, () => true, () => new OneAnswer(body, statesLength), Running, () => AppClocks.At(Now), TimeSpan.FromSeconds(30));
        var result = Task.Run(() => check.CheckNow(CancellationToken.None)).GetAwaiter().GetResult();
        return (result, check.Available);
    }

    private static string Release(string tag, string page, bool prerelease, bool draft) =>
        JsonSerializer.Serialize(new { tag_name = tag, html_url = page, prerelease, draft, name = "PoolWatch " + tag, body = "What changed.", assets = Array.Empty<object>() });

    private static Gen<SemVersion> Versions =>
        from major in Gen.Choose(0, 3)
        from minor in Gen.Choose(0, 3)
        from patch in Gen.Choose(0, 4)
        from pre in Gen.Elements("", "", "rc.1", "beta")
        select new SemVersion(major, minor, patch, pre);

    [Fact]
    public void AnUpdateIsOfferedOnlyForAStableNewerReleaseWithItsOwnPage()
    {
        var releases =
            from v in Versions
            from prefix in Gen.Elements("v", "", "V")
            from prerelease in Gen.Elements(false, false, true)
            from draft in Gen.Elements(false, false, true)
            from path in Gen.Elements(ReleasePaths)
            from page in Gen.Elements("its own", "another release's", "a download")
            select (v, tag: prefix + v, prerelease, draft, path, page);
        ForAll(200, releases, r =>
        {
            string url = r.page switch
            {
                "its own" => r.path + "tag/" + r.tag,
                "another release's" => r.path + "tag/v9.9.9",
                _ => r.path + "download/" + r.tag + "/PoolWatch.exe",
            };
            var (result, available) = Ask(Encoding.UTF8.GetBytes(Release(r.tag, url, r.prerelease, r.draft)));
            bool stable = !r.v.IsPreRelease && !r.prerelease && !r.draft;
            var expected = !stable ? UpdateOutcome.UpToDate
                : r.page != "its own" ? UpdateOutcome.Failed
                : r.v.CompareTo(Running) > 0 ? UpdateOutcome.Newer
                : UpdateOutcome.UpToDate;
            Assert.Equal(new UpdateResult(Now, expected), result);
            Assert.Equal(expected == UpdateOutcome.Newer ? new UpdateRelease(r.v.ToString(), url) : null, available);
        });
    }

    [Fact]
    public void AnyAnswerEndsTheCheckAndAnUpdateOnlyEverOpensThatReleasesPage()
    {
        string[] values =
        [
            "\"v1.2.4\"", "\"v99.0.0\"", "\"V2.0.0\"", "\"1.2.4\"", "\"v1.2.4+build\"", "\"v1.2.4-rc.1\"", "\"v1.2.3\"",
            "\"https://github.com/someone-else/poolwatch/releases/tag/v99.0.0\"",
            .. ReleasePaths.SelectMany(path => new[]
            {
                JsonSerializer.Serialize(path + "tag/v99.0.0"),
                JsonSerializer.Serialize(path + "download/v99.0.0/PoolWatch.exe"),
                JsonSerializer.Serialize(path + "tag/v99.0.0?x=1"),
            }),
        ];
        var newer = from path in Gen.Elements(ReleasePaths)
                    from tag in Gen.Elements("v1.2.4", "v2.0.0")
                    select Release(tag, path + "tag/" + tag, false, false);
        var seeds = Gen.OneOf(newer, Gen.Elements(ReleasePaths).Select(path => Release("v2.0.0-rc.1", path + "tag/v2.0.0-rc.1", true, false)));
        // And an answer that would offer an update but for its size: just over the limit, so it must be refused.
        var bodies = Gen.OneOf(
            AsBytes(Mutated(seeds, values)),
            JustOver(newer, UpdateCheck.MaxResponseBytes).Select(t => Encoding.UTF8.GetBytes(t)),
            AnyBytes);
        var answers = from body in bodies from statesLength in Gen.Elements(true, false) select (body, statesLength);
        ForAll(300, answers, a =>
        {
            var (result, available) = Ask(a.body, a.statesLength); // an answer that ends the check without an outcome fails here
            Assert.Equal(Now, result.CheckedUtc);
            if (a.body.Length > UpdateCheck.MaxResponseBytes) Assert.Equal(UpdateOutcome.Failed, result.Outcome); // too large: refused
            Assert.Equal(available is not null, result.Outcome == UpdateOutcome.Newer);
            if (available is null) return;
            Assert.True(SemVersion.TryParse(available.Version, out var version), available.Version);
            Assert.False(version!.IsPreRelease);
            Assert.True(version.CompareTo(Running) > 0, available.Version);
            Assert.True(ReleasePage.IsValid(available.PageUrl), available.PageUrl);
            using var answer = JsonDocument.Parse(a.body);
            string tag = answer.RootElement.GetProperty("tag_name").GetString()!;
            Assert.Contains(tag, new[] { "v" + version, "V" + version, version.ToString() });
            Assert.Contains(available.PageUrl, ReleasePaths.Select(path => path + "tag/" + tag));
            Assert.Equal(answer.RootElement.GetProperty("html_url").GetString(), available.PageUrl);
        });
    }

    /// <summary>
    /// Cases the property found: reading the tag or the page threw (JsonElement.GetString refuses half of a surrogate pair
    /// written as an escape, and bytes that are not UTF-8), so the check ended with no outcome.
    /// </summary>
    [Theory]
    [InlineData("""{ "tag_name": "\ud800", "html_url": "x" }""")]
    [InlineData("""{ "tag_name": "v1.2.4", "prerelease": false, "draft": false, "html_url": "\udc00" }""")]
    public void AnAnswerWithHalfOfASurrogatePairFailsTheCheck(string json) =>
        Assert.Equal(new UpdateResult(Now, UpdateOutcome.Failed), Ask(Encoding.UTF8.GetBytes(json)).Result);

    [Fact]
    public void AnAnswerWithBytesThatAreNotUtf8FailsTheCheck()
    {
        byte[] body = [.. Encoding.UTF8.GetBytes("""{ "tag_name": "v1.2."""), 0xFF, .. Encoding.UTF8.GetBytes("""4", "html_url": "x" }""")];
        Assert.Equal(new UpdateResult(Now, UpdateOutcome.Failed), Ask(body).Result);
    }
}
