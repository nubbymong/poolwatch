using System.Text;
using System.Text.Json;

namespace PoolWatch.Core.Storage.Preparation;

public enum PreparationVerdict { Consistent, Inconsistent, Uncertain }
public sealed record PreparationCheckVerdict(PreparationCheckId Id, PreparationVerdict Verdict);

/// <summary>Only permitted verdicts survive validation. The pasted text is not kept.</summary>
public sealed class VerificationReply
{
    private const int MaxReplyBytes = 4096;
    private readonly string _runId;
    private readonly string _evidenceDigest;
    public IReadOnlyList<PreparationCheckVerdict> Verdicts { get; }

    private sealed record Reply(string RequestId, string RunId, string Rules, string EvidenceDigest, Item[] Verdicts);
    private sealed record Item(string Id, string Verdict);

    private VerificationReply(VerificationPrompt preview, PreparationCheckVerdict[] verdicts)
    {
        _runId = preview.RunId;
        _evidenceDigest = preview.EvidenceDigest;
        Verdicts = Array.AsReadOnly(verdicts);
    }

    public static VerificationReply? TryAccept(PreparationRun current, VerificationPrompt preview, string reply,
        bool totalsShownAsComplete = false)
    {
        if (reply.Length is 0 or > MaxReplyBytes || Encoding.UTF8.GetByteCount(reply) > MaxReplyBytes) return null;
        try
        {
            if (JsonSerializer.Deserialize<Reply>(reply, PreparationReviewJson.Options) is not { } data ||
                data.RequestId != preview.RequestId || data.RunId != preview.RunId || data.Rules != VerificationPrompt.Rules ||
                data.EvidenceDigest != preview.EvidenceDigest || data.Verdicts is null ||
                data.Verdicts.Length != preview.Checks.Count || !VerificationPrompt.Matches(current, data.RunId, data.EvidenceDigest, totalsShownAsComplete))
                return null;

            var issued = preview.Checks.ToDictionary(id => id.ToString(), StringComparer.Ordinal);
            var accepted = new List<PreparationCheckVerdict>(issued.Count);
            foreach (Item item in data.Verdicts)
            {
                if (item?.Id is not { } code || !issued.Remove(code, out var id) || ParseVerdict(item.Verdict) is not { } verdict)
                    return null;
                accepted.Add(new(id, verdict));
            }
            return new(preview, accepted.OrderBy(item => item.Id).ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PreparationVerdict? ParseVerdict(string? verdict) => verdict switch
    {
        "consistent" => PreparationVerdict.Consistent,
        "inconsistent" => PreparationVerdict.Inconsistent,
        "uncertain" => PreparationVerdict.Uncertain,
        _ => null
    };

    internal bool Matches(PreparationRun run, bool totalsShownAsComplete) =>
        VerificationPrompt.Matches(run, _runId, _evidenceDigest, totalsShownAsComplete);
}
