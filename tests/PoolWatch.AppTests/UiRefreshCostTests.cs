using PoolWatch.Core.Impact;
using PoolWatch.Core.Services;
using PoolWatch.Ui;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public sealed class UiRefreshCostTests
{
    [Fact]
    public void HiddenGraphDropsDataAndReturnsWithoutANewSample()
    {
        // MainForm needs the whole app. Read its refresh wiring as GrowthViewTests does for hiding the window.
        string refresh = MainWindowLayoutTests.Block(UiSource("MainForm.cs"), "private void RefreshVisible(bool force)");
        const string visibility = "bool graphVisible = !IsAdvanced || _tabs.SelectedIndex == 0;";
        const string transition = "if (graphVisible != _graphVisible)";
        const string sampleGuard = "if (_engine.SampleCount != _statusSamples || force)";
        int visibleAt = refresh.IndexOf(visibility, StringComparison.Ordinal);
        Assert.True(visibleAt >= 0, "the graph is visible in Simple and on Pool causes");
        int transitionAt = refresh.IndexOf(transition, StringComparison.Ordinal);
        int sampleAt = refresh.IndexOf(sampleGuard, StringComparison.Ordinal);
        Assert.True(transitionAt > visibleAt && sampleAt > transitionAt, "handle the visibility change before checking for a new sample");

        string change = MainWindowLayoutTests.Block(refresh, transition);
        Assert.Matches(@"^\s*_graphVisible = graphVisible;\s*if \(graphVisible\)\s*\{\s*_statusSamples = -1;\s*\}\s*else\s*\{\s*_chart.Release\(\);\s*_growthRead = null;\s*\}\s*$", change);
        string outsideChange = refresh.Replace(change, "", StringComparison.Ordinal);
        Assert.DoesNotContain("_chart.Release()", outsideChange, StringComparison.Ordinal);
        Assert.DoesNotContain("_growthRead = null", outsideChange, StringComparison.Ordinal);
        Assert.DoesNotContain("_statusSamples = -1", outsideChange, StringComparison.Ordinal);

        string sample = MainWindowLayoutTests.Block(refresh, sampleGuard);
        string graph = MainWindowLayoutTests.Block(sample, "if (graphVisible)");
        foreach (string graphWork in new[]
                 {
                     "_chart.StartedUtc = UiData.StartedUtc(_analysis);",
                     "_chart.SetData(UiData.Chart(_analysis, _chart.Span));",
                     "_chart.SetClears(UiData.Clears(_analysis, _chart.Span));",
                     "_growth.Show(_window, GrowthOf(_window.Span));",
                     "var (columns, total) = UiData.Ram(_analysis, _chart.Span);",
                     "_chart.SetRam(columns, total);",
                 })
            Assert.Contains(graphWork, graph, StringComparison.Ordinal);

        string outsideGraph = refresh.Replace(graph, "", StringComparison.Ordinal);
        foreach (string read in new[] { "UiData.StartedUtc(", "UiData.Chart(", "UiData.Clears(", "GrowthOf(", "UiData.Ram(" })
            Assert.DoesNotContain(read, outsideGraph, StringComparison.Ordinal);

        // A forced refresh still updates the header and active page even if it cannot read the graph.
        Assert.Contains("UpdateHeader(state);", sample.Replace(graph, "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("UpdateHeader(state);", graph, StringComparison.Ordinal);
        string pages = refresh[(refresh.IndexOf(sample, sampleAt, StringComparison.Ordinal) + sample.Length)..];
        Assert.Contains("ReadSimple(force);", pages, StringComparison.Ordinal);
        Assert.Contains("switch (_tabs.SelectedIndex)", pages, StringComparison.Ordinal);
        Assert.Contains("case 0: RefreshCauses(force); break;", pages, StringComparison.Ordinal);
        Assert.Contains("case 1: _servicesTab.Refresh(); break;", pages, StringComparison.Ordinal);
        Assert.Contains("case 2: _tasksTab.Refresh(); break;", pages, StringComparison.Ordinal);
    }

    [Fact]
    public void UnchangedServiceCostsLeaveCellsAlone()
    {
        using var host = new Form { Size = new Size(1000, 700) };
        var list = new ServiceListView { Dock = DockStyle.Fill };
        foreach (string column in ServiceRows.Columns) list.Columns.Add(column, 120);
        host.Controls.Add(list);
        host.CreateControl();
        _ = list.Handle;
        var rows = SomeServices.Rows();
        list.SetRows(rows);
        list.SetTicks(["DiagTrack", "SomeVendorSvc"]);
        list.SetCollapsed(ServiceRows.WindowsId, true);

        ListViewItem ItemOf(string name) => list.Items.Cast<ListViewItem>().Single(i => i.Tag is ServiceOption o && o.Service.Name == name);
        ListViewItem.ListViewSubItem CostOf(string name) => ItemOf(name).SubItems[ServiceRows.CostColumn];
        void Refresh(IReadOnlyList<ServiceRow> expectedRows, string text, ImpactLevel? level)
        {
            var costed = new List<ServiceOption>();
            list.UpdateCosts(option =>
            {
                costed.Add(option);
                return (text, level);
            });
            Assert.Equal(expectedRows.Select(r => r.Option), costed);
        }

        var item = ItemOf("SomeVendorSvc");
        item.Selected = true;
        var cost = CostOf("SomeVendorSvc");
        Assert.DoesNotContain(list.Items.Cast<ListViewItem>(), i => i.Tag is ServiceOption o && o.Service.Name == "DiagTrack");

        Refresh(rows, "Measured cost", ImpactLevel.Low);
        Assert.Equal("Measured cost", cost.Text);
        object? meter = cost.Tag;
        Assert.Equal(ImpactLevel.Low, Assert.IsType<ImpactLevel>(meter));
        for (int i = 0; i < 2; i++)
        {
            Refresh(rows, "Measured cost", ImpactLevel.Low);
            Assert.Same(meter, cost.Tag);
        }

        Refresh(rows, "New reading", ImpactLevel.Low);
        Assert.Equal("New reading", cost.Text);
        Assert.Same(meter, cost.Tag); // text alone leaves the meter alone
        Refresh(rows, "New reading", ImpactLevel.High);
        Assert.Equal("New reading", cost.Text);
        Assert.Equal(ImpactLevel.High, Assert.IsType<ImpactLevel>(cost.Tag));
        Refresh(rows, "New reading", null);
        Assert.Equal("New reading", cost.Text);
        Assert.Null(cost.Tag);
        Assert.Same(item, Assert.Single(list.SelectedItems.Cast<ListViewItem>()));
        Assert.Equal(["DiagTrack", "SomeVendorSvc"], list.Ticked);

        list.SetCollapsed(ServiceRows.WindowsId, false);
        Assert.Equal("New reading", CostOf("DiagTrack").Text);
        Assert.Null(CostOf("DiagTrack").Tag);
        Assert.True(ItemOf("DiagTrack").Checked);
        Assert.Same(ItemOf("SomeVendorSvc"), Assert.Single(list.SelectedItems.Cast<ListViewItem>()));

        var replacement = SomeServices.Rows();
        list.SetRows(replacement);
        Refresh(replacement, "After Refresh", ImpactLevel.Medium);
        Assert.Equal("After Refresh", CostOf("SomeVendorSvc").Text);
        Assert.Equal(ImpactLevel.Medium, Assert.IsType<ImpactLevel>(CostOf("SomeVendorSvc").Tag));
        Assert.Equal("New reading", rows.Single(r => r.Name == "SomeVendorSvc").Cells[ServiceRows.CostColumn]);
        Assert.Same(ItemOf("SomeVendorSvc"), Assert.Single(list.SelectedItems.Cast<ListViewItem>()));
        Assert.True(ItemOf("SomeVendorSvc").Checked);
        Assert.Equal(["DiagTrack", "SomeVendorSvc"], list.Ticked);

        string source = UiSource("ServiceListView.cs");
        string setRows = MainWindowLayoutTests.Block(source, "public void SetRows(IReadOnlyList<ServiceRow> rows)");
        string update = MainWindowLayoutTests.Block(source, "public void UpdateCosts(");
        Assert.Contains("new Dictionary<string, ServiceRow>(StringComparer.OrdinalIgnoreCase)", setRows, StringComparison.Ordinal);
        Assert.Contains("byName[r.Name] = r;", setRows, StringComparison.Ordinal); // the last matching row wins
        Assert.DoesNotContain("Dictionary<", update, StringComparison.Ordinal);
        Assert.Contains("r.Cells[ServiceRows.CostColumn] != text", update, StringComparison.Ordinal);
        Assert.Contains("bool textChanged = sub.Text != text;", update, StringComparison.Ordinal);
        Assert.Matches(@"if \(textChanged\)\s*sub.Text = text;", update);
    }

    [Fact]
    public void OnlyTheVisibleRingRepaints()
    {
        using var host = new Form();
        var header = new PoolHeaderView { Compact = true };
        host.Controls.Add(header);
        var first = new HeaderFacts
        {
            PoolNow = "8.4 GB",
            PoolSplit = "paged 4.6 GB, non-paged 3.8 GB",
            Trend = TrendKind.Up,
            TrendAmount = "243 MB",
            TrendText = "up in the last 10 min",
            NextTitle = "Next clear in 37 min",
            NextText = "Last at 08:59: freed 914 MB",
            Ring = 0.25,
        };
        Assert.True(header.Show(first, "First trend tip", "First next clear tip"));
        header.Size = new Size(1052, header.NeededHeight(1052));
        _ = header.Handle;
        Paint();
        Point At(string text)
        {
            var bounds = header.Painted.Single(p => p.Text == text).Bounds;
            return new Point(bounds.Left + 2, bounds.Top + 2);
        }

        void Paint()
        {
            using var bitmap = new Bitmap(header.Width, header.Height);
            header.DrawToBitmap(bitmap, new Rectangle(Point.Empty, header.Size));
        }

        var trendAt = At(first.TrendAmount);
        var nextAt = At(first.NextTitle);
        Assert.Equal("First trend tip", header.TipAt(trendAt));
        Assert.Equal("First next clear tip", header.TipAt(nextAt));
        var repaints = new List<Rectangle>();
        header.Invalidated += (_, e) => repaints.Add(e.InvalidRect);

        var compact = first with { Ring = 0.5 };
        Assert.False(header.Show(compact, "Current trend tip", "Current next clear tip"));
        Assert.Empty(repaints);
        Assert.Equal(compact, header.Facts);
        Assert.Equal("Kernel pool now 8.4 GB (paged 4.6 GB, non-paged 3.8 GB). 243 MB up in the last 10 min. Next clear in 37 min. Last at 08:59: freed 914 MB.", header.AccessibleName);
        Assert.Equal("Current trend tip", header.TipAt(trendAt));
        Assert.Equal("Current next clear tip", header.TipAt(nextAt));

        // The trend colour is visible in compact mode, even though no measured text changes.
        var warned = compact with { TrendTone = HeaderTone.Watch };
        Assert.False(header.Show(warned, "", ""));
        Assert.Equal(header.ClientRectangle, Assert.Single(repaints));
        repaints.Clear();
        var down = warned with { Trend = TrendKind.Down, TrendTone = HeaderTone.Good, TrendText = "down in the last 10 min" };
        Assert.True(header.Show(down, "", ""));
        Assert.Equal(header.ClientRectangle, Assert.Single(repaints));
        Paint();
        Assert.Contains(header.Painted, p => p.Text == "down in 10 min");
        Assert.Equal(down.Spoken, header.AccessibleName);

        header.Compact = false;
        header.Height = header.NeededHeight(header.Width);
        repaints.Clear();
        var expanded = down with { Ring = 0.75 };
        Assert.False(header.Show(expanded, "", ""));
        Assert.Equal(header.ClientRectangle, Assert.Single(repaints));
        Assert.Equal(expanded, header.Facts);
    }

    private static string UiSource(string file) =>
        File.ReadAllText(Path.Combine(TrayIconsTests.RepoRoot(), "src", "PoolWatch", "Ui", file));
}
