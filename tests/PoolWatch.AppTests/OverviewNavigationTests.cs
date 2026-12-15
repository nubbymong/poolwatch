using PoolWatch.Ui;

namespace PoolWatch.AppTests;

public sealed class OverviewNavigationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinaryFirstOpenReadsOverviewWithTheSavedPreference(bool advanced)
    {
        var window = new Window(advanced);
        var gate = window.Gate();

        gate.Start(showWindow: false);
        Assert.Empty(window.Reads);
        gate.ShowWindow();
        Assert.Equal(new SuiteView(SuiteArea.Overview, advanced), Assert.Single(window.Reads));

        window.View.Open(SuiteArea.Reports);
        window.Reads.Clear();
        gate.ShowWindow();
        Assert.Empty(window.Reads);
        Assert.Equal(new SuiteView(SuiteArea.Reports, advanced), window.View.Current);

        window.Minimized = true;
        gate.ShowWindow();
        Assert.Equal(new SuiteView(SuiteArea.Reports, advanced), Assert.Single(window.Reads));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ColdMemoryNoticesReadMemoryOnceAndKeepThePreference(bool tokenGuard, bool recordsOpen)
    {
        var window = new Window(advanced: true) { RecordsOpen = recordsOpen };
        var gate = window.Gate();
        var offers = new List<SuiteView>();

        if (tokenGuard) gate.ShowTokenGuard(() => offers.Add(window.View.Current));
        else gate.ShowMemory();
        if (recordsOpen)
        {
            Assert.Empty(window.Reads);
            Assert.Empty(offers);
            window.RecordsOpen = false;
            gate.RecordsClosed();
            gate.RecordsClosed();
        }

        var expected = new SuiteView(SuiteArea.Memory, true);
        Assert.Equal(expected, Assert.Single(window.Reads));
        if (tokenGuard) Assert.Equal(expected, Assert.Single(offers));
        else Assert.Empty(offers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANoticeSelectsMemoryBeforeReadingTheOpenOrRestoredWindow(bool minimized)
    {
        var window = new Window(advanced: false);
        var gate = window.Gate();
        gate.ShowWindow();
        window.View.Open(SuiteArea.Processes);
        window.Minimized = minimized;
        window.Reads.Clear();

        gate.ShowMemory();

        Assert.Equal(new SuiteView(SuiteArea.Memory, false), Assert.Single(window.Reads));
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(1, false, false)]
    [InlineData(2, false, true)]
    public void ColdSuggestionsReadOnlyTheirDestination(int tab, bool advanced, bool startup)
    {
        var window = new Window(advanced: false);

        window.Gate().ShowAdvanced(tab);

        var area = tab == 0 ? SuiteArea.Memory : SuiteArea.Services;
        Assert.Equal(new SuiteView(area, advanced, startup), Assert.Single(window.Reads));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FinishingSetupReadsOverviewInTheNewlyChosenPreference(bool advanced)
    {
        var window = new Window(advanced: !advanced);

        window.Gate().SetupClosed(finished: true, advanced, advancedBefore: !advanced);

        Assert.Equal(new SuiteView(SuiteArea.Overview, advanced), Assert.Single(window.Reads));
    }

    private sealed class Window
    {
        private bool _advanced;
        private ViewSwitch? _view;
        private bool _visible;

        public Window(bool advanced) => _advanced = advanced;

        public bool RecordsOpen { get; set; }
        public bool Minimized { get; set; }
        public List<SuiteView> Reads { get; } = [];
        public ViewSwitch View
        {
            get
            {
                if (_view is not null) return _view;
                _view = new ViewSwitch(layout => layout(), _ => { }, ReadVisible);
                _view.Show(_advanced);
                return _view;
            }
        }

        public FirstRunGate Gate() => new(completed: () => true, smoke: false, openSetup: () => { }, showMain: Show,
            switchToAdvanced: tab => View.FollowSuggestion(tab), switchView: advanced => View.Show(advanced),
            rememberView: value => _advanced = value, startUpdates: () => { },
            openRecords: () => { }, recordsOpen: () => RecordsOpen, selectMemory: () => View.Open(SuiteArea.Memory));

        private void Show()
        {
            _ = View;
            if (_visible && !Minimized) return;
            _visible = true;
            Minimized = false;
            ReadVisible();
        }

        private void ReadVisible()
        {
            if (_visible && !Minimized) Reads.Add(View.Current);
        }
    }
}
