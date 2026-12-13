using PoolWatch.Ui;

namespace PoolWatch.AppTests;

public sealed class OpeningNoticeTests
{
    private sealed class Receipt(Action close) : IDisposable
    {
        public void Dispose() => close();
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public void OnlyAnExplicitDesktopStartNeedsFeedback(bool tray, bool smoke, bool expected) =>
        Assert.Equal(expected, OpeningNotice.ForStartup(tray, smoke));

    [Fact]
    public void FeedbackAppearsBeforeOpeningAndIsRemovedOnReturn()
    {
        var order = new List<string>();
        var feedback = new OpeningFeedback();
        feedback.Open(true, Show, () => order.Add("open"));
        Assert.Equal(["paint", "open", "close"], order);

        IDisposable Show()
        {
            order.Add("paint");
            return new Receipt(() => order.Add("close"));
        }
    }

    [Fact]
    public void AnAlreadyVisibleWindowIsActivatedWithoutAnIndicator()
    {
        int shown = 0, opened = 0;
        new OpeningFeedback().Open(false, () => { shown++; return null; }, () => opened++);
        Assert.Equal(0, shown);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void ASecondRequestDuringOpeningDoesNotCreateAnotherWindow()
    {
        int shown = 0, opened = 0;
        var feedback = new OpeningFeedback();
        feedback.Open(true, Show, () =>
        {
            opened++;
            feedback.Open(true, Show, () => opened++);
        });
        Assert.Equal(1, shown);
        Assert.Equal(1, opened);

        IDisposable? Show() { shown++; return null; }
    }

    [Fact]
    public void AFailedOpenClosesTheNoticeAndPermitsAnotherAttempt()
    {
        int closed = 0, opened = 0;
        var feedback = new OpeningFeedback();
        var error = new InvalidOperationException("open failed");
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() =>
            feedback.Open(true, () => new Receipt(() => closed++), () => throw error)));
        feedback.Open(true, () => new Receipt(() => closed++), () => opened++);
        Assert.Equal(2, closed);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void AnUnavailableIndicatorDoesNotStopTheOriginalOpen()
    {
        int opened = 0;
        new OpeningFeedback().Open(true, () => null, () => opened++);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void TrayAndStartupKeepTheirOwnRoutes()
    {
        string ui = Path.Combine(TrayIconsTests.RepoRoot(), "src", "PoolWatch", "Ui");
        string tray = File.ReadAllText(Path.Combine(ui, "TrayApp.cs"));
        string runner = File.ReadAllText(Path.Combine(ui, "UiRunner.cs"));
        Assert.Contains("_icon.DoubleClick += (_, _) => ShowWindow();", tray);
        Assert.Contains("menu.Items.Add(\"Open AI Dev Companion\", null, (_, _) => ShowWindow());", tray);
        Assert.Contains("ShowSignal.Listen(() => _ui.Post(_ => ShowWindow(), null)", tray);
        Assert.Contains("_icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _ = _guardTray.Clicked(); };", tray);
        Assert.Contains("_gate.Start(showWindow);", tray);
        Assert.Contains("_gate.ShowWindow", tray);
        Assert.Contains("OpeningNotice.ForStartup(opt.Tray, smoke)", runner);
        Assert.Contains("_gate.UsesGuideForOpen ? _guide is { Visible: true } : _form is { Visible: true }", tray);
        Assert.Contains("_opening.Open(!Setup.Smoke && !visible, () => OpeningNotice.TryShow(_engine.Log.Info), open);", tray);
        Assert.Contains("public void ShowWindow() => OpenWindow(_gate.ShowWindow);", tray);
        Assert.Contains("private void ShowTokenGuard() => OpenWindow(() => _gate.ShowTokenGuard(OfferTokenGuard));", tray);
        Assert.Contains("form.BeginInvoke(form.ShowTokenGuardOffer);", tray);
        Assert.Contains("Opening AI Dev Companion", OpeningNotice.Message);
    }
}
