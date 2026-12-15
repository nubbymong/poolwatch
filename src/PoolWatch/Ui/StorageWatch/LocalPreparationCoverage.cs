using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Ui.StorageWatch;

internal sealed partial class LocalPreparationForm
{
    private int _coveragePage;
    private const int RowsPerPage = 8;

    private void CoverageDetail(PreparationRun run)
    {
        Title("What we checked");
        Add("Each number identifies a location in this check. The results use directory entries, without reading file contents.");
        Add("Windows Update downloads, Delivery Optimization and $WinREAgent are excluded to protect system and recovery files. Links and offline files are skipped.", _fonts.Small);
        Add("Depth starts at each approved folder. A limited check follows at most five selected children. Largest seen only covers entries reached.", _fonts.Small);
        Add("Observed sizes are not an estimate of what you can safely delete.", _fonts.Bold);

        var results = run.Results.ToDictionary(r => r.Id, StringComparer.Ordinal);
        int start = _coveragePage * RowsPerPage;
        int end = Math.Min(start + RowsPerPage, run.Plan.Length);
        if (end > start) Add($"Locations {start + 1}–{end} of {run.Plan.Length}", _fonts.Bold);
        for (int index = start; index < end; index++)
        {
            var plan = run.Plan[index];
            if (!results.TryGetValue(plan.Id, out var result)) continue;
            string purpose = plan.Purpose switch
            {
                "WindowsTemporary" => "Windows temporary files",
                "ToolTemporary" => "Tool temporary files",
                "Repository" => "Git markers",
                "Cache" => "Cache",
                "DiskImage" => "Virtual disk file",
                _ => "Approved location"
            };
            if (plan.HarnessId is { } id && plan.Purpose != "DiskImage") purpose = _name(id) + "   ·   " + purpose;
            Add($"{index + 1}.   {OnDrive(purpose, result.Drive)}    ·    {result.Status}", _fonts.Bold);
            string reading = result.Markers is int markers ? $"{markers:N0} markers" :
                result.Bytes is long bytes ? $"{bytes:N0} bytes" : "Not measured";
            string scope = plan.Purpose == "DiskImage" ? "Named file" :
                $"{(plan.Bounded ? "Limited" : "Direct")}    ·    Depth limit {plan.Depth}";
            Add($"{scope}    ·    {result.Entries:N0} entries seen    ·    {reading}", _fonts.Small);
            var notes = new List<string>();
            if (result.Reason != RootReason.None) notes.Add(result.Reason switch
            {
                RootReason.Denied => "Access denied",
                RootReason.Absent => "Location absent",
                RootReason.Duplicate => "Already counted",
                RootReason.Deferred => "Deferred to limit overhead",
                RootReason.Reparse => "Redirected folder excluded",
                RootReason.Limit => "Limit reached",
                RootReason.NotApproved => "Outside the approved locations",
                _ => result.Reason.ToString()
            });
            if (result.Limit != PreparationLimit.None) notes.Add("Limit  " + result.Limit);
            if (result.UsedFallback) notes.Add("Alternate directory reader");
            if (result.SkippedLinks > 0) notes.Add($"{result.SkippedLinks:N0} links skipped");
            if (result.OfflineEntries > 0) notes.Add($"{result.OfflineEntries:N0} offline entries");
            if (notes.Count > 0) Add(string.Join("   ·   ", notes), _fonts.Small);
            if (result.LargestSeen.Length != 0)
                Add("Largest seen among direct children   ·   " +
                    string.Join(", ", result.LargestSeen.Select(child => $"{child.Bytes:N0} bytes")), _fonts.Small);
        }
        if (end < run.Plan.Length) ActionButton("More locations", () => { _coveragePage++; Sync(true); });
        if (start > 0) ActionButton("Previous locations", () => { _coveragePage--; Sync(true); });
    }
}
