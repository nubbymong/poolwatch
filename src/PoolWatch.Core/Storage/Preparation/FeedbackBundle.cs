using System.Text.Json;

namespace PoolWatch.Core.Storage.Preparation;

/// <summary>Exact feedback preview and save text. The caller decides whether to save it after a user action.</summary>
public sealed class FeedbackBundle
{
    private sealed record Units(string Length, string Time, string Entries);
    private enum LengthBasis { Unknown, LogicalLength, AllocationEstimate }
    private sealed record Length(PreparationCheckEvidence.Category Category, LengthBasis Basis, ulong? ObservedBytes);
    private sealed record Counts(Length[] ObservedByCategory, PreparationCheckEvidence.HarnessCount[] Harnesses,
        long RepositoryAndWorktreeMarkers);
    private sealed record Document(int Format, Units Units, PreparationCheckEvidence.Summary Coverage, Counts Counts,
        PreparationCheckEvidence.Gap[] Gaps, IReadOnlyList<PreparationCheckId> Findings,
        IReadOnlyList<PreparationCheckVerdict> Verdicts);

    public string Text { get; }

    private FeedbackBundle(Document data) => Text = JsonSerializer.Serialize(data, PreparationReviewJson.Options);

    public static FeedbackBundle? Create(PreparationRun current, VerificationReply? review = null,
        bool totalsShownAsComplete = false)
    {
        if (!current.Finished || !current.Valid()) return null;
        var sizing = current.Machine!.Volumes.ToDictionary(v => v.DriveLetter, v => v.Sizing);
        var lengths = PreparationCheckEvidence.Measured(current).Where(m => m.Result.Bytes >= 0)
            .GroupBy(m => (m.Category, Basis: Basis(m, sizing))).OrderBy(g => g.Key.Category).ThenBy(g => g.Key.Basis)
            .Select(g => new Length(g.Key.Category, g.Key.Basis,
                PreparationCheckEvidence.DisplayBytes(PreparationCheckEvidence.SumBytes(g)))).ToArray();
        var counts = new Counts(lengths, PreparationCheckEvidence.Harnesses(current),
            current.Results.Sum(r => (long)(r.Markers ?? 0)));
        return new(new Document(1, new Units("bytes", "milliseconds", "count"),
            PreparationCheckEvidence.CoverageFor(current), counts, PreparationCheckEvidence.Gaps(current),
            AnomalyRules.Check(current, totalsShownAsComplete).Findings,
            review?.Matches(current, totalsShownAsComplete) == true ? review.Verdicts : []));
    }

    private static LengthBasis Basis(PreparationCheckEvidence.Measure measure,
        IReadOnlyDictionary<char, PreparationVolumeSizing> sizing) =>
        measure.Category == PreparationCheckEvidence.Category.DiskImage ? LengthBasis.LogicalLength :
        measure.Result.Drive is { } drive ? sizing.GetValueOrDefault(drive) switch
        {
            PreparationVolumeSizing.LogicalLength => LengthBasis.LogicalLength,
            PreparationVolumeSizing.AllocationEstimate => LengthBasis.AllocationEstimate,
            _ => LengthBasis.Unknown
        } : LengthBasis.Unknown;
}
