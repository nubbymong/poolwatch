using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PoolWatch.Core.Storage.Preparation;

/// <summary>The exact user-previewed request. A new preview issues a fresh request ID.</summary>
public sealed class VerificationPrompt
{
    internal const string Rules = "preparation-v1";
    private const string Instructions = """
        Check only the supplied Local Preparation observations. Use no tools, files or network.
        C1 checks category length against capacity and reports confirmed cross-category overlap.
        C2 checks for absent expected locations of a verified installation.
        C4 checks for invalid file lengths, C5 for partial coverage presented as complete, and C6 for read failures without a reason.
        A gap is unknown. Report no inference of ownership, reclaimable space or deeper coverage.
        Reply with one JSON object, without Markdown or extra text. Echo requestId, runId, rules and evidenceDigest exactly.
        The only other field is verdicts. Include each ID from checks exactly once, with fields id and verdict.
        Use consistent, inconsistent or uncertain. Add no words, fields or numerical claims.
        """;
    private static readonly IReadOnlyList<PreparationCheckId> Issued = Array.AsReadOnly(new[]
    {
        PreparationCheckId.C1, PreparationCheckId.C2, PreparationCheckId.C4, PreparationCheckId.C5, PreparationCheckId.C6
    });

    private sealed record Request(string Instructions, string RequestId, string RunId, string Rules, string EvidenceDigest,
        IReadOnlyList<PreparationCheckId> Checks, ReviewEvidence Evidence);
    private sealed record ReviewEvidence(PreparationCheckEvidence.Summary Coverage,
        PreparationCheckEvidence.Gap[] Gaps, PreparationCheckEvidence.HarnessCount[] Harnesses,
        Volume[] Volumes, Readings[] WithoutVolume, long RepositoryAndWorktreeMarkers, PreparationCheckEvidence.Signals Signals,
        bool TotalsShownAsComplete, IReadOnlyList<PreparationCheckId> Findings);
    private sealed record Volume(int Slot, ulong? CapacityBytes, ulong? FreeBytes, ulong? AvailableBytes, PreparationVolumeSizing Sizing,
        PreparationVolumeReason Gap, Readings[] Observations);
    private sealed record Readings(PreparationCheckEvidence.Category Category, ulong? ObservedBytes);

    public string Text { get; }
    public IReadOnlyList<PreparationCheckId> Checks => Issued;
    internal string RequestId { get; }
    internal string RunId { get; }
    internal string EvidenceDigest { get; }

    private VerificationPrompt(Guid runId, ReviewEvidence evidence, string digest)
    {
        RequestId = Guid.NewGuid().ToString("D");
        RunId = runId.ToString("D");
        EvidenceDigest = digest;
        Text = JsonSerializer.Serialize(new Request(Instructions, RequestId, RunId, Rules, EvidenceDigest, Checks, evidence),
            PreparationReviewJson.Options);
    }

    /// <summary>Builds a request from a committed measured or checked run, after the user asks to check it.</summary>
    public static VerificationPrompt? Create(PreparationRun run, bool totalsShownAsComplete = false)
    {
        if (!run.Finished || !run.Valid()) return null;
        var evidence = Project(run, totalsShownAsComplete);
        return new(run.RunId, evidence, Digest(run, evidence));
    }

    internal static bool Matches(PreparationRun run, string runId, string evidenceDigest, bool totalsShownAsComplete) =>
        run.Finished && run.Valid() && runId == run.RunId.ToString("D") &&
        evidenceDigest == Digest(run, Project(run, totalsShownAsComplete));

    private static string Digest(PreparationRun run, ReviewEvidence evidence)
    {
        var hashed = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Rules,
            Knowledge = run.Digest,
            run.Revision,
            Evidence = evidence
        }, PreparationReviewJson.Options);
        return Convert.ToHexStringLower(SHA256.HashData(hashed));
    }

    private static ReviewEvidence Project(PreparationRun run, bool totalsShownAsComplete)
    {
        var measured = PreparationCheckEvidence.Measured(run);
        var byDrive = PreparationCheckEvidence.BytesByDrive(measured).ToLookup(row => row.Drive);
        var volumes = run.Machine!.Volumes.OrderBy(v => v.DriveLetter).Select((v, index) => new Volume(index + 1,
            v.Capacity?.TotalBytes, v.Capacity?.FreeBytes, v.Capacity?.AvailableBytes, v.Sizing, v.Reason,
            byDrive[v.DriveLetter].Select(row => new Readings(row.Category,
                PreparationCheckEvidence.DisplayBytes(row.Bytes))).ToArray())).ToArray();
        var known = run.Machine.Volumes.Select(v => v.DriveLetter).ToHashSet();
        var withoutVolume = measured.Where(m => m.Result.Bytes >= 0 &&
            (m.Result.Drive is not { } drive || !known.Contains(drive)))
            .GroupBy(m => m.Category).OrderBy(g => g.Key)
            .Select(g => new Readings(g.Key, PreparationCheckEvidence.DisplayBytes(PreparationCheckEvidence.SumBytes(g)))).ToArray();
        return new(PreparationCheckEvidence.CoverageFor(run), PreparationCheckEvidence.Gaps(run),
            PreparationCheckEvidence.Harnesses(run), volumes, withoutVolume,
            run.Results.Sum(r => (long)(r.Markers ?? 0)), PreparationCheckEvidence.SignalsFor(run), totalsShownAsComplete,
            AnomalyRules.Check(run, totalsShownAsComplete).Findings);
    }
}

internal static class PreparationReviewJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 16,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
}
