using PoolWatch.Ui;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public sealed class SuiteSidebarTests
{
    private static readonly string[] WatchNames = ["Memory Watch", "Process Watch", "Service Watch", "Storage Watch"];

    [Theory]
    [InlineData(1080, 100, false)]
    [InlineData(760, 100, true)]
    [InlineData(1080, 150, false)]
    [InlineData(760, 150, true)]
    public void NavigationFitsAndKeepsAllEightDestinations(int logicalWidth, int percentage, bool compact)
    {
        int Scale(int logical) => (int)Math.Round(logical * percentage / 100d);
        using var form = new Form { ClientSize = new Size(Scale(logicalWidth), Scale(540)), AutoScaleMode = AutoScaleMode.None };
        using var tips = new ToolTip();
        using var sidebar = new SuiteSidebar(_ => { }, Scale, tips);
        sidebar.Size = new Size(sidebar.Width, form.ClientSize.Height);
        sidebar.FitWidth(form.ClientSize.Width);
        Assert.Equal(WatchNames, sidebar.VisibleWatches());

        form.Controls.Add(sidebar);
        _ = form.Handle;
        form.PerformLayout();
        Assert.Equal(DockStyle.Left, sidebar.Dock);
        Assert.Equal(form.ClientSize.Height, sidebar.Height);
        Assert.InRange(sidebar.Width, Scale(compact ? 44 : 180), Scale(compact ? 56 : 196));

        var banner = Assert.Single(sidebar.Controls.OfType<BrandBanner>());
        Assert.Equal(!compact, WindowFitTests.OwnVisible(banner));

        var buttons = Buttons(sidebar);
        Assert.Equal(["Overview", .. WatchNames, "Active changes", "Reports & history", "Settings"], buttons.Select(b => b.AccessibleName));
        Assert.Equal(compact ? Enumerable.Repeat("", 8) : ["Overview", "Memory", "Processes", "Services", "Storage",
            "Active changes", "Reports & history", "Settings"], buttons.Select(b => b.Text));
        Assert.All(buttons, button =>
        {
            Assert.True(button.TabStop);
            Assert.Equal(button.AccessibleName, tips.GetToolTip(button));
        });
        Assert.True(buttons[5].Top - buttons[4].Bottom > buttons[4].Top - buttons[3].Bottom);
        var problems = new List<string>();
        MainForm.ClippedControls(form, problems, WindowFitTests.OwnVisible);
        Assert.Empty(problems);
    }

    [Fact]
    public void SidebarUsesTheTransparentCompanionArtworkWithoutABox()
    {
        using var tips = new ToolTip();
        using var sidebar = new SuiteSidebar(_ => { }, n => n, tips);
        var brand = Assert.Single(sidebar.Controls.OfType<BrandBanner>());
        Assert.Equal("AI Dev Companion", brand.AccessibleName);
        Assert.Equal((int)Math.Round(brand.Width * 206d / 760), brand.Height);
        if (SystemInformation.HighContrast) return;
        using var image = new Bitmap(brand.Width, brand.Height);
        foreach (var background in new[] { Color.FromArgb(246, 247, 249), Color.FromArgb(21, 21, 23), Color.White })
        {
            sidebar.BackColor = background;
            brand.DrawToBitmap(image, brand.ClientRectangle);
            Assert.Equal(background.ToArgb(), image.GetPixel(0, 0).ToArgb());
            Assert.Equal(background.ToArgb(), image.GetPixel(image.Width - 1, image.Height - 1).ToArgb());
            // Sample the lower line of lettering, excluding the symbol and the violet prefix.
            int readable = 0;
            for (int y = image.Height / 2; y < 4 * image.Height / 5; y++)
                for (int x = image.Width / 4; x < 17 * image.Width / 20; x++)
                    if (Math.Abs(background.GetBrightness() - image.GetPixel(x, y).GetBrightness()) > .6) readable++;
            Assert.True(readable > 100, $"The Companion lettering blends into {background}.");
        }
    }

    [Fact]
    public void HighlightChangesTheAccessibleSelectionWithoutOpeningADestination()
    {
        using var tips = new ToolTip();
        var opened = new List<SuiteArea>();
        using var sidebar = new SuiteSidebar(opened.Add, n => n, tips);
        sidebar.FitWidth(1080);

        var buttons = Buttons(sidebar);
        Assert.Equal("Overview", Assert.Single(buttons, IsSelected).AccessibleName);
        sidebar.Highlight(SuiteArea.Memory);
        sidebar.FitWidth(760);
        Assert.Equal("Memory Watch", Assert.Single(buttons, IsSelected).AccessibleName);
        Assert.Empty(opened);

        foreach (var button in buttons) button.AccessibilityObject.DoDefaultAction();
        Assert.Equal(Enum.GetValues<SuiteArea>(), opened);
    }

    private static Button[] Buttons(SuiteSidebar sidebar) =>
        sidebar.Controls.OfType<Button>().Where(WindowFitTests.OwnVisible).OrderBy(b => b.TabIndex).ToArray();

    private static bool IsSelected(Button button) => button.AccessibilityObject.State.HasFlag(AccessibleStates.Selected);
}
