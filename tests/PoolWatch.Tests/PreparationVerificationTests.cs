using System.Text.Json;
using System.Text.Json.Nodes;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Tests;

public sealed class PreparationVerificationTests
{
    private const string RootId = "synthetic-project-filename.txt";
    private const string HarnessId = "synthetic-harness-name";

    [Fact]
    public void CapacityAndConfirmedOverlapRaiseOnlyTheDriveWarning()
    {
        Assert.Empty(AnomalyRules.Check(Run()).Findings);
        var large = Run(Root(bytes: 101));
        Assert.Equal(PreparationCheckId.C1, Assert.Single(AnomalyRules.Check(large).Findings));
        Assert.Equal(PreparationCheckId.C1, Assert.Single(AnomalyRules.Check(
            Run(Root() with { CrossCategoryOverlap = true })).Findings));
        Assert.Empty(AnomalyRules.Check(Run(Root() with
            { Status = RootStatus.Skipped, Bytes = null, Reason = RootReason.Duplicate })).Findings);
    }

    [Theory]
    [InlineData(100, 50, 25)]
    [InlineData(100, 110, 110)]
    [InlineData(0, 0, 0)]
    public void QuotaLimitedOrUnavailableTotalsDoNotRaiseCapacityWarning(int total, int free, int available)
    {
        var run = Run(Root(bytes: 101));
        var volume = run.Machine!.Volumes[0] with
        {
            Capacity = new((ulong)total, (ulong)free, (ulong)available)
        };
        var quota = run with { Machine = new([volume], false) };
        Assert.DoesNotContain(PreparationCheckId.C1, AnomalyRules.Check(quota).Findings);
        var overlap = quota with { Results = [quota.Results[0] with { CrossCategoryOverlap = true }] };
        Assert.Contains(PreparationCheckId.C1, AnomalyRules.Check(overlap).Findings);
    }

    [Fact]
    public void UnknownSizeUsesCommittedMeasurementsInsteadOfMarkerPresence()
    {
        var fixture = Run();
        var plan = fixture.Plan[0] with { HarnessId = HarnessId };
        var failed = fixture.Results[0] with { Status = RootStatus.Skipped, Reason = RootReason.Denied, Bytes = null };
        var run = fixture with
        {
            Plan = [plan], Results = [failed], Harnesses = [new(HarnessId, HarnessEvidence.Verified, false, false)]
        };
        Assert.Equal(1, AnomalyRules.Check(run).ConfirmedHarnessesWithUnknownSize);
        var measured = run with { Results = [Root(bytes: 0)], Harnesses = [new(HarnessId, HarnessEvidence.Verified, false, true)] };
        Assert.Equal(0, AnomalyRules.Check(measured).ConfirmedHarnessesWithUnknownSize);
    }

    [Fact]
    public void VerifiedHarnessEvidenceWithAnUnreadableGapKeepsRunPartial()
    {
        var harness = new HarnessFact(HarnessId, HarnessEvidence.Verified, false, false);
        var run = Run() with { Harnesses = [harness] };
        Assert.False(run.Partial);
        var partial = run with { Harnesses = [harness with { EvidenceGap = true }] };
        Assert.True(partial.Partial);
    }

    [Fact]
    public void StoredHarnessFactsRequireAnExplicitEvidenceGap()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HarnessFact>(
            """{"Id":"codex","Evidence":1,"ExpectedAbsent":false,"NoReadableLocation":false}"""));
    }

    [Fact]
    public void CategoryTotalsArePerDriveAndDoNotOverflow()
    {
        var run = Run(Root(bytes: 60));
        var extra = new RootPlan("another-root", PreparationPhase.Caches, 6, "Cache");
        var second = Root(bytes: 60) with { Id = extra.Id };
        var grouped = run with { Plan = [run.Plan[0], extra], Results = [run.Results[0], second] };
        Assert.Equal(PreparationCheckId.C1, Assert.Single(AnomalyRules.Check(grouped).Findings));
        var distinct = grouped with { Plan = [grouped.Plan[0], extra with { Purpose = "DiskImage" }] };
        Assert.Empty(AnomalyRules.Check(distinct).Findings);

        var huge = grouped with { Results = [Root(bytes: long.MaxValue), second with { Bytes = long.MaxValue }] };
        Assert.Equal(PreparationCheckId.C1, Assert.Single(AnomalyRules.Check(huge).Findings));
    }

    [Fact]
    public void OnlyConfirmedAbsenceRaisesTheMissingLocationWarning()
    {
        var run = Run() with { Harnesses = [new(HarnessId, HarnessEvidence.Verified, true, true)] };
        var result = AnomalyRules.Check(run);
        Assert.Equal(PreparationCheckId.C2, Assert.Single(result.Findings));
        Assert.Equal(1, result.ConfirmedHarnessesWithUnknownSize);
        var trace = run with { Harnesses = [new(HarnessId, HarnessEvidence.Trace, true, true)] };
        Assert.Empty(AnomalyRules.Check(trace).Findings);
        Assert.Equal(0, AnomalyRules.Check(trace).ConfirmedHarnessesWithUnknownSize);
        var preview = VerificationPrompt.Create(run)!;
        Assert.DoesNotContain("C3", preview.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidLengthAndOverstatedCoverageRaiseDistinctWarnings()
    {
        Assert.Equal(PreparationCheckId.C4, Assert.Single(AnomalyRules.Check(Run(Root(bytes: -1))).Findings));
        Assert.Equal(PreparationCheckId.C4, Assert.Single(AnomalyRules.Check(Run(Root() with
            { Status = RootStatus.Skipped, Bytes = null, Reason = RootReason.InvalidLength })).Findings));
        var partial = Run(Root() with { Status = RootStatus.Partial, Limit = PreparationLimit.Entries });
        Assert.Empty(AnomalyRules.Check(partial).Findings);
        Assert.Equal(PreparationCheckId.C5, Assert.Single(AnomalyRules.Check(partial, totalsShownAsComplete: true).Findings));
        Assert.Empty(AnomalyRules.Check(Run(), totalsShownAsComplete: true).Findings);
    }

    [Fact]
    public void FailedRootWithoutReasonRaisesAnExplanationWarning()
    {
        var failed = Root() with { Status = RootStatus.Skipped, Bytes = null, NativeError = 5 };
        Assert.Equal(PreparationCheckId.C6, Assert.Single(AnomalyRules.Check(Run(failed)).Findings));
        Assert.Empty(AnomalyRules.Check(Run(failed with { Reason = RootReason.Denied })).Findings);
    }

    [Fact]
    public void PreviewBindsVerdictsAndOmitsSourceNames()
    {
        var run = Run() with { Harnesses = [new(HarnessId, HarnessEvidence.Trace, false, false)] };
        var preview = Assert.IsType<VerificationPrompt>(VerificationPrompt.Create(run));
        Assert.Equal(new[] { PreparationCheckId.C1, PreparationCheckId.C2, PreparationCheckId.C4,
            PreparationCheckId.C5, PreparationCheckId.C6 }, preview.Checks);
        foreach (string withheld in new[] { RootId, HarnessId, run.Digest, "driveLetter", "nativeError" })
            Assert.DoesNotContain(withheld, preview.Text, StringComparison.OrdinalIgnoreCase);
        var reply = Assert.IsType<VerificationReply>(VerificationReply.TryAccept(run, preview, Reply(preview).ToJsonString()));
        Assert.Equal(preview.Checks.Count, reply.Verdicts.Count);
        Assert.All(reply.Verdicts, verdict => Assert.Equal(PreparationVerdict.Consistent, verdict.Verdict));
    }

    [Theory]
    [InlineData("runId")]
    [InlineData("requestId")]
    [InlineData("rules")]
    [InlineData("evidenceDigest")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("wrong")]
    [InlineData("number")]
    [InlineData("verdict")]
    [InlineData("duplicateField")]
    [InlineData("oversized")]
    public void ReplyRejectsAnythingOutsideTheReviewedRequest(string defect)
    {
        var run = Run();
        var preview = VerificationPrompt.Create(run)!;
        var reply = Reply(preview);
        var verdicts = reply["verdicts"]!.AsArray();
        switch (defect)
        {
            case "missing": verdicts.RemoveAt(0); break;
            case "duplicate": verdicts[1]!["id"] = "C1"; break;
            case "wrong": verdicts[0]!["id"] = "C3"; break;
            case "number": verdicts[0]!["number"] = 9; break;
            case "verdict": verdicts[0]!["verdict"] = "A free-text assessment"; break;
            case "duplicateField":
            case "oversized": break;
            default: reply[defect] = "changed"; break;
        }
        string json = reply.ToJsonString();
        if (defect == "duplicateField") json = json.Insert(1, "\"rules\":\"duplicate\",");
        if (defect == "oversized") json += new string(' ', 8192);
        Assert.Null(VerificationReply.TryAccept(run, preview, json));
    }

    [Fact]
    public void ChangedEvidenceOrAnotherPreviewCannotReuseTheOldReply()
    {
        var run = Run();
        var preview = VerificationPrompt.Create(run)!;
        string response = Reply(preview).ToJsonString();
        Assert.Null(VerificationReply.TryAccept(run, VerificationPrompt.Create(run)!, response));
        Assert.Null(VerificationReply.TryAccept(run with { Digest = new string('b', 64) }, preview, response));
        Assert.Null(VerificationReply.TryAccept(run with { Results = [Root(bytes: 30)] }, preview, response));
        Assert.Null(VerificationReply.TryAccept(run with { Status = PreparationStatus.Running }, preview, response));
    }

    [Fact]
    public void FeedbackExportsOnlyAllowlistedEvidenceAndCurrentVerdicts()
    {
        var run = Run(Root() with { Status = RootStatus.Partial, Reason = RootReason.Denied, NativeError = 5 });
        var preview = VerificationPrompt.Create(run)!;
        var reply = Assert.IsType<VerificationReply>(VerificationReply.TryAccept(run, preview, Reply(preview).ToJsonString()));
        var bundle = Assert.IsType<FeedbackBundle>(FeedbackBundle.Create(run, reply));
        using var json = JsonDocument.Parse(bundle.Text);
        Assert.Equal(new[] { "format", "units", "coverage", "counts", "gaps", "findings", "verdicts" },
            json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(5, json.RootElement.GetProperty("verdicts").GetArrayLength());
        Assert.Contains("Denied", bundle.Text, StringComparison.Ordinal);
        foreach (string withheld in new[] { RootId, HarnessId, run.RunId.ToString("D"), run.Digest,
            "instructions", "nativeError", "driveLetter", "requestId", "evidenceDigest" })
            Assert.DoesNotContain(withheld, bundle.Text, StringComparison.OrdinalIgnoreCase);
        using var stale = JsonDocument.Parse(FeedbackBundle.Create(run with { Results = [Root(bytes: 30)] }, reply)!.Text);
        Assert.Equal(0, stale.RootElement.GetProperty("verdicts").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, stale.RootElement.GetProperty("counts").GetProperty("repositoryAndWorktreeMarkers").ValueKind);
        Assert.Null(FeedbackBundle.Create(run with { Status = PreparationStatus.Deferred }));
    }

    private static JsonObject Reply(VerificationPrompt preview)
    {
        var request = JsonNode.Parse(preview.Text)!.AsObject();
        var reply = new JsonObject();
        foreach (string key in new[] { "runId", "requestId", "rules", "evidenceDigest" })
            reply[key] = request[key]!.DeepClone();
        var verdicts = new JsonArray();
        foreach (var id in preview.Checks)
            verdicts.Add(new JsonObject { ["id"] = id.ToString(), ["verdict"] = "consistent" });
        reply["verdicts"] = verdicts;
        return reply;
    }

    private static RootResult Root(long bytes = 40) => new(RootId, 'Q', RootStatus.Complete,
        RootReason.None, PreparationLimit.None, 1, bytes, null, false, 0, 0, 0, 1);

    private static PreparationRun Run(RootResult? root = null)
    {
        var initial = new RootPlan(RootId, PreparationPhase.Caches, 6, "Cache");
        var started = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var volume = new PreparationVolumeFact('Q', PreparationDriveKind.Fixed, PreparationFileSystem.Ntfs,
            PreparationVolumeSizing.LogicalLength, PreparationVolumeReason.None,
            new PreparationVolumeCapacity(100, 50, 50), null, null, null, null, null);
        return PreparationRun.Begin(Guid.NewGuid(), started, "2026-12-15.1", new string('a', 64), [initial]) with
        {
            Phase = PreparationPhase.Compose, Status = PreparationStatus.Measured, Completed = started.AddSeconds(1),
            Entries = 2, ActiveMs = 10, Results = [root ?? Root()], Machine = new([volume], false)
        };
    }
}
