using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

internal sealed partial class LocalPreparationForm
{
    private static string OnDrive(string label, char? drive) => drive is char letter ? $"{letter}:    {label}" : label;

    private void Report(PreparationRun run)
    {
        if (_detail == "check") { Checks(run); return; }
        if (_detail == "feedback") { Feedback(run); return; }
        var model = PreparationModel.Build(run);
        if (_detail is not null)
        {
            ReportDetail(run, model);
            ActionButton("Back", () => Detail(null), true);
            return;
        }
        Title("Environment overview");
        Add($"{model.Date.ToLocalTime():d MMM yyyy  HH:mm}    ·    Knowledge {model.Revision}    ·    " +
            (run.Partial ? "Partial coverage" : "Checked locations complete"), _fonts.Small);
        var drive = Block(model.Drives.Title, model.Drives.Summary);
        foreach (var row in model.Drives.Leading)
        {
            Row(drive, $"{row.Label}   {row.Value}   ·   {row.Coverage}", row.Source, row.Caveat);
            if (row.Bar is { } bar) drive.Controls.Add(new CapacityStrip(bar, S(8), row.Label + " " + row.Value));
        }
        EndBlock(drive, "Drive details", "drives", model.Drives.Remaining);
        var tools = Block(model.Harnesses.Title, model.Harnesses.Summary);
        foreach (var row in model.Harnesses.Leading)
        {
            var chip = Line($"{_name(row.Id)}    ·    {row.Value}", _fonts.Small, SetupTheme.Ink);
            chip.BackColor = SetupTheme.AccentSoft;
            tools.Controls.Add(chip);
            _tips.SetToolTip(chip, row.Source + " " + row.Coverage);
        }
        EndBlock(tools, "Tool details", "tools", model.Harnesses.Remaining);
        var sizes = Block(model.Space.Title, model.Space.Summary);
        foreach (var row in model.Space.Leading)
            Row(sizes, $"{OnDrive(row.Label, row.DriveLetter)}   {row.Value}   ·   {row.Coverage}", row.Source, row.Caveat);
        EndBlock(sizes, "Space details", "space", model.Space.Remaining);
        var markers = Block(model.Repositories.Title, model.Repositories.Summary);
        foreach (var row in model.Repositories.Leading)
            Row(markers, $"{OnDrive(row.Label, row.DriveLetter)}   {row.Value}   ·   {row.Coverage}", row.Source, row.Caveat);
        Row(markers, "A marker can be a repository, a worktree or a submodule. Projects elsewhere are outside this count.", "", "");
        EndBlock(markers, "Marker details", "markers", model.Repositories.Remaining);
        Pair(drive, tools);
        Pair(sizes, markers);
        if (run.Conservative) Add("A recent Memory Watch reading was unavailable for part of this check. We used one worker.", _fonts.Small);
        Add("Windows administrator rights were used for this check. Observed files can still be in use.", _fonts.Small);
        ActionButton("Close", Close, true);
        ActionButton("Coverage", () => { _coveragePage = 0; Detail("coverage"); });
        ActionButton("Check results", () => { if (_session.RecordCheck()) Detail("check"); });
        ActionButton("Feedback", () => Detail("feedback"));
        if (!_session.Snapshot.Draining) ActionButton("New check", ExplainAgain);
        else Add("Windows is finishing a read. Late results won’t change this report.", _fonts.Small);
    }

    private void Pair(Control left, Control right)
    {
        var pair = new StorageRow(S(12), 1, 1);
        pair.Controls.AddRange([left, right]);
        _body.Controls.Add(pair);
    }

    private StorageColumn Block(string title, string summary)
    {
        var column = new StorageColumn(S(6)) { BackColor = SetupTheme.Soft, Padding = new Padding(S(14)) };
        column.Controls.Add(Line(title, _fonts.Card, SetupTheme.Ink));
        column.Controls.Add(Line(summary, _fonts.Small, SetupTheme.Muted));
        return column;
    }

    private void Row(StorageColumn block, string text, string source, string caveat)
    {
        var label = Line(text, _fonts.Small, SetupTheme.Ink);
        label.AccessibleDescription = (source + " " + caveat).Trim();
        if (label.AccessibleDescription.Length > 0) _tips.SetToolTip(label, label.AccessibleDescription);
        block.Controls.Add(label);
    }

    private void EndBlock(StorageColumn column, string text, string page, int remaining)
    {
        if (remaining > 0) column.Controls.Add(Line($"{remaining} more in details", _fonts.Small, SetupTheme.Muted));
        var view = ButtonFor(text, () => Detail(page));
        view.MinimumSize = new(0, view.Needed.Height);
        column.Controls.Add(view);
    }

    private void ReportDetail(PreparationRun run, PreparationOverview model)
    {
        void Item(string label, string value, string coverage, string source, string caveat)
        {
            Add($"{label}    {value}    ·    {coverage}", _fonts.Bold);
            Add((source + " " + caveat).Trim(), _fonts.Small);
        }
        switch (_detail)
        {
            case "drives":
                Title(model.Drives.Title);
                Add("Bars show only measured categories and free space. Unmeasured space is left blank.");
                foreach (var row in model.Drives.Rows)
                {
                    var fact = run.Machine!.Volumes.First(v => v.DriveLetter == row.DriveLetter);
                    string fileSystem = fact.FileSystem switch
                    {
                        PreparationFileSystem.Ntfs => "NTFS",
                        PreparationFileSystem.ReFs => "ReFS",
                        PreparationFileSystem.Fat32 => "FAT32",
                        PreparationFileSystem.ExFat => "exFAT",
                        _ => "File system unknown"
                    };
                    Item($"{row.Label}   {fileSystem}", row.Value, row.Coverage, row.Source, row.Caveat);
                    if (fact.Capacity is { } quota && quota.AvailableBytes != quota.FreeBytes)
                        Add("Windows reports a different allowance for your account. The bar is hidden.", _fonts.Small);
                }
                break;
            case "tools":
                Title(model.Harnesses.Title);
                Add("A trace is not proof that a tool is installed or in use. We do not infer installation dates.");
                foreach (var row in model.Harnesses.Rows)
                    Item(_name(row.Id), row.Value, row.Coverage, row.Source, _behaviour?.Invoke(row.Id) ?? "");
                int unknown = AnomalyRules.Check(run).ConfirmedHarnessesWithUnknownSize;
                if (unknown > 0) Add($"Installed tools with no readable size information  ·  {unknown}");
                break;
            case "space":
                Title(model.Space.Title);
                foreach (var row in model.SpaceDetails)
                    Item(OnDrive(row.Label, row.DriveLetter), row.Value, row.Coverage, row.Source, row.Caveat);
                break;
            case "markers":
                Title(model.Repositories.Title);
                Add("We counted marker locations without opening them. Worktrees and submodules can each have their own marker.");
                foreach (var row in model.Repositories.Rows)
                    Item(OnDrive(row.Label, row.DriveLetter), row.Value, row.Coverage, row.Source, row.Caveat);
                break;
            case "coverage":
                CoverageDetail(run);
                break;
        }
        var c = run.Coverage;
        Add("Coverage across this check", _fonts.Bold);
        Add("This check used administrator rights. Only approved local locations were in scope.", _fonts.Small);
        Add($"{c.Attempted:N0} locations    ·    {c.Complete:N0} complete    ·    {c.Partial:N0} partial    ·    {c.Skipped:N0} skipped    ·    {c.Interrupted:N0} interrupted");
        Add($"{c.Entries:N0} entries seen in {c.ActiveMs / 1000.0:N1} seconds of active work.");
        if (c.Limit != PreparationLimit.None) Add($"The check reached a limit    ·    {c.Limit}");
        foreach (var group in run.Results.Where(r => r.Reason != RootReason.None).GroupBy(r => r.Reason))
            Add($"{group.Key}    ·    {group.Count():N0} locations", _fonts.Small);
    }

    private sealed class CapacityStrip : Control
    {
        private readonly PreparationBar _bar;
        public CapacityStrip(PreparationBar bar, int height, string label)
        {
            _bar = bar;
            MinimumSize = new Size(0, height);
            AccessibleName = label;
            AccessibleRole = AccessibleRole.Graphic;
            TabStop = false;
            SetStyle(ControlStyles.ResizeRedraw, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_bar.TotalBytes == 0) return;
            int x = 0;
            void Part(ulong value, Color color)
            {
                int length = (int)Math.Min(Width - x, Width * (double)value / _bar.TotalBytes);
                if (length <= 0) return;
                using var brush = new SolidBrush(color);
                e.Graphics.FillRectangle(brush, x, 0, length, Height);
                x += length;
            }
            Part(_bar.FreeBytes, SetupTheme.Empty);
            foreach (var part in _bar.Segments)
                Part(part.Bytes, part.Purpose switch
                {
                    "Cache" => SetupTheme.AccentLine, "ToolTemporary" => SetupTheme.Accent,
                    _ => SetupTheme.Icon
                });
        }
    }
}
