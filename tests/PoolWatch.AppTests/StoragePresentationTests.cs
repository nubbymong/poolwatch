using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;
using PoolWatch.Ui;
using PoolWatch.Ui.Setup;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public sealed class StoragePresentationTests
{
    private static readonly StorageKnowledge Knowledge = StorageInstallationCatalogue.LoadDeployed(new StorageDiscoveryBudget(default))!.Knowledge;
    private static readonly Installation Example = new("i001", "v04", "Codex", "Command line", "npm", "F:", MethodEvidence.Likely,
        [new("GlobalPackage", null), new("TargetCreated", new DateOnly(2025, 10, 3))]);

    [Theory]
    [InlineData("local")]
    [InlineData("reviewed")]
    [InlineData("empty")]
    [InlineData("partial")]
    [InlineData("confirmed")]
    public void SummaryHasNoTimeline(string scenario)
    {
        bool reviewed = scenario is "reviewed" or "confirmed";
        var state = new StorageBaseline
        {
            Step = scenario == "confirmed" ? StorageStep.Confirmed : StorageStep.Review,
            Environment = new([], [], Partial: false),
            Inventory = new(scenario == "empty" ? [] : [Example], Partial: scenario == "partial") { Knowledge = Knowledge },
            PlanConfirmed = reviewed,
            Findings = reviewed ? [new("i001", "npm", null, "GlobalPackage", null)] : [],
        };

        using var session = new StorageWizardSession(new NoDiscovery(), new Checkpoint(state), upgrade: false);
        using var form = new StorageWatchForm(session);
        var controls = Children(form).ToArray();
        var tables = controls.OfType<StorageTable>().ToArray();
        var words = controls.Select(c => c.Text).Concat(tables.Select(t => t.AccessibleName))
            .Concat(tables.SelectMany(t => t.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText)))
            .Concat(tables.SelectMany(t => t.Rows.Cast<DataGridViewRow>()
                .SelectMany(r => r.Cells.Cast<DataGridViewCell>().Select(c => c.Value?.ToString()))));
        string text = string.Join(" ", words);
        Assert.DoesNotContain("date", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("timeline", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("2025", text, StringComparison.Ordinal);
        if (scenario == "empty")
        {
            Assert.Empty(tables);
            Assert.Contains("No coding app installations", text, StringComparison.Ordinal);
        }
        else
        {
            var grid = Assert.Single(tables);
            Assert.Equal(["Product", "Variant", "Install method", "Drive"],
                grid.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText));
            Assert.DoesNotContain("Current use", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(reviewed ? "npm (reviewed)" : "Likely npm", text, StringComparison.Ordinal);
        }
        if (scenario == "partial") Assert.Contains("Some sources could not be checked", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopyAndPasteReviewAppearsOnlyWhenASupportedCliWasDetected(bool foundProvider)
    {
        Installation other = new("i001", "v01", "ChatGPT", "Desktop app", "Unknown", "F:", MethodEvidence.Unknown,
            [new("WindowsPackage", null)]);
        var state = new StorageBaseline
        {
            Step = StorageStep.InstalledApps,
            Environment = new([], [], Partial: false),
            Inventory = new([foundProvider ? Example : other], Partial: false) { Knowledge = Knowledge },
        };

        using var session = new StorageWizardSession(new NoDiscovery(), new Checkpoint(state), upgrade: false);
        using var form = new StorageWatchForm(session);
        var controls = Children(form).ToArray();
        Assert.Equal(foundProvider, controls.Any(control => control.Text == "Review by copy and paste"));
        Assert.DoesNotContain(controls, control => control.Text == "Review results");
        Assert.DoesNotContain(controls, control => control is ComboBox);
    }

    [Fact]
    public void EarlierMethodAnswerDisplaysNoDates()
    {
        var scale = new SetupScale(96, 1, 96);
        using var fonts = new SetupFonts(scale);
        using var content = new StorageWatchPages(scale, fonts).CurrentFindings(new StorageBaseline
        {
            Inventory = new([Example], Partial: false) { Knowledge = Knowledge },
            PlanConfirmed = true,
            Findings = [new("i001", "npm", new DateOnly(2025, 10, 3), "TargetCreated", "None")],
        });
        var table = Assert.Single(Children(content).OfType<StorageTable>());
        Assert.Equal(["Installation", "Local method", "Suggested method"],
            table.Columns.Cast<DataGridViewColumn>().Select(c => c.HeaderText));
        var row = Assert.Single(table.Rows.Cast<DataGridViewRow>());
        Assert.Equal(["Codex · Command line", "Likely npm", "npm"],
            row.Cells.Cast<DataGridViewCell>().Select(cell => Assert.IsType<string>(cell.Value)));
    }

    [Fact]
    public void DriveLabelRequiresCurrentIdentity()
    {
        var environment = new StorageEnvironment(
            [new("C:", "", "NTFS"), new("F:", "", "NTFS"), new("G:", "", "Unknown"), new("H:", "Renamed", "NTFS")],
            [], Partial: true) { VerifiedWindowsDrive = "F:" };

        Assert.Equal(["Unlabelled", "Windows (system drive)", "Unreadable", "Renamed"], Labels(environment));
        Assert.Equal("Renamed", StorageWatchPages.DisplayLabel("Renamed", readable: true, verifiedWindowsRoot: true));
        Assert.Equal("Unreadable", StorageWatchPages.DisplayLabel("", readable: false, verifiedWindowsRoot: true));
        Assert.Equal(["Unlabelled", "Unlabelled", "Unreadable", "Renamed"], Labels(environment with { VerifiedWindowsDrive = "Z:" }));

        // A checkpoint holds raw volume facts. A letter used by Windows on another check cannot re-label this old list.
        string saved = JsonSerializer.Serialize(environment);
        Assert.DoesNotContain("Windows (system drive)", saved, StringComparison.Ordinal);
        var legacy = JsonSerializer.Deserialize<StorageEnvironment>(saved)!;
        Assert.Null(legacy.VerifiedWindowsDrive);
        Assert.Equal(["Unlabelled", "Unlabelled", "Unreadable", "Renamed"], Labels(legacy));
        Assert.Equal("", legacy.Drives[1].Label);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void TablesFitAShortWindowWithLongFacts(float scale)
    {
        var environment = new StorageEnvironment(
            [new("F:", "Example development volume with a rather long name", "NTFS")],
            [new(new string('W', 95), "WSL 2", "Unknown")], Partial: false);
        var inventory = new InstallationInventory([Example with { Product = new string('W', 85) }], Partial: false)
        {
            Knowledge = Knowledge,
        };
        foreach (var step in new[] { StorageStep.EnvironmentFacts, StorageStep.InstalledApps, StorageStep.Review })
        {
            using var session = new StorageWizardSession(new NoDiscovery(),
                new Checkpoint(new StorageBaseline { Step = step, Environment = environment, Inventory = inventory }), upgrade: false);
            using var form = new StorageWatchForm(session, scale);
            form.FitTo(new Rectangle(0, 0, 900, 530));
            Assert.Empty(form.LayoutProblems(WindowFitTests.OwnVisible));
            foreach (var table in Children(form).OfType<StorageTable>())
            {
                Assert.Empty(table.SelectedRows.Cast<DataGridViewRow>());
                Assert.Empty(table.SelectedCells.Cast<DataGridViewCell>());
                Assert.All(table.Rows.Cast<DataGridViewRow>(), row => Assert.True(row.Height > 0));
                Assert.True(table.Columns.Cast<DataGridViewColumn>().Sum(c => c.Width) <= table.ClientSize.Width);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableUsesVioletOrSystemSelectionAndSeparateFocus(bool highContrast)
    {
        var scale = new SetupScale(96, 1, 96);
        using var fonts = new SetupFonts(scale);
        using var table = new KeyboardTable(scale, fonts);
        table.ApplyColors(highContrast);

        Assert.Empty(table.SelectedRows.Cast<DataGridViewRow>());
        table.MoveToSecondRow();
        Assert.Equal(1, Assert.Single(table.SelectedRows.Cast<DataGridViewRow>()).Index);
        Assert.Equal(highContrast ? SystemColors.Highlight : UiColors.AccentSoft, table.DefaultCellStyle.SelectionBackColor);
        Assert.Equal(highContrast ? SystemColors.HighlightText : UiColors.Ink, table.DefaultCellStyle.SelectionForeColor);
        Assert.Equal(highContrast ? SystemColors.HighlightText : UiColors.Accent, table.FocusOutline(selected: true));
        Assert.Equal(highContrast ? SystemColors.WindowText : UiColors.Accent, table.FocusOutline(selected: false));
    }

    private sealed class KeyboardTable(SetupScale scale, SetupFonts fonts) :
        StorageTable(scale, fonts, "Example table", [("Example column", 100)], [["First"], ["Second"]])
    {
        public void MoveToSecondRow()
        {
            CurrentCell = Rows[0].Cells[0];
            Assert.Empty(SelectedRows.Cast<DataGridViewRow>());
            ProcessDataGridViewKey(new KeyEventArgs(Keys.Down));
        }
    }

    private static string[] Labels(StorageEnvironment environment)
    {
        using var session = new StorageWizardSession(new NoDiscovery(),
            new Checkpoint(new StorageBaseline { Step = StorageStep.EnvironmentFacts, Environment = environment }), upgrade: false);
        using var form = new StorageWatchForm(session);
        var table = Assert.Single(Children(form).OfType<StorageTable>(), t => t.AccessibleName == "Windows drives");
        return table.Rows.Cast<DataGridViewRow>().Select(r => Assert.IsType<string>(r.Cells[1].Value)).ToArray();
    }

    private static IEnumerable<Control> Children(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Children(c)));

    private sealed class NoDiscovery : IStorageDiscovery
    {
        public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token) => throw new InvalidOperationException();
        public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token) => throw new InvalidOperationException();
    }

    private sealed class Checkpoint(StorageBaseline initial) : IStorageStore
    {
        public StorageBaseline Load() => initial;
        public bool Save(StorageBaseline state) => throw new InvalidOperationException();
    }
}
