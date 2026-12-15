using PoolWatch.Analysis;
using PoolWatch.Core;
using PoolWatch.Core.Correlation;
using PoolWatch.Core.Detection;
using PoolWatch.Core.Findings;
using PoolWatch.Core.Growth;
using PoolWatch.Core.Util;
using PoolWatch.Core.Incidents;
using PoolWatch.Core.Knowledge;
using PoolWatch.Core.Model;
using PoolWatch.Core.Recommendations;
using PoolWatch.Engine;
using PoolWatch.Engine.Changes;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.Ui;

/// <summary>
/// The main window opens on Overview unless a specific area was requested. The sidebar selects a single
/// area. Memory, services and processes share the existing engine, and only the visible page reads
/// its data. The Simple/Advanced preference survives navigation. Closing hides the window and stops
/// its refresh timer. Storage, Settings and Active changes retain their own windows.
/// </summary>
internal sealed class MainForm : Form
{
    private readonly MonitorEngine _engine;
    private readonly AnalysisPipeline _analysis;
    private readonly UiActions _actions;
    private readonly SetupContext _context;
    private readonly ViewState? _view;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10_000 };
    private readonly ToolTip _tips = new() { AutoPopDelay = 30_000, InitialDelay = 400 };

    // The header: the facts on the left (they draw themselves, so a refresh never blanks them), the buttons on the right
    // (only Clear now in the Simple view).
    private readonly Panel _header = new() { Dock = DockStyle.Top };
    private readonly PoolHeaderView _headerView = new() { Dock = DockStyle.Fill };
    private readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
    private readonly List<Button> _headerButtons = [];
    private readonly List<Button> _hideOnServiceTabs = [];
    private PoolStatusKind _statusKind = PoolStatusKind.Collecting;

    // The two views and the footer they share.
    private readonly SimpleView _simple = new() { Dock = DockStyle.Fill };
    private readonly TableLayoutPanel _advanced = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = SystemColors.Window };
    private readonly TableLayoutPanel _footer = new() { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 5, RowCount = 1 };
    private readonly SuiteSidebar _sidebar;
    private readonly SuiteHeading _heading;
    private readonly SuitePanel _reports;
    private readonly OverviewPanel _overview;
    private OverviewChanges? _overviewChanges;
    private Task<StorageOverviewText>? _pendingStatus;
    /// <summary>Active changes: the window that lists every change in effect, with the count beside it.</summary>
    private readonly LinkLabel _activeChanges = new() { Text = "Active changes", AutoSize = true, UseMnemonic = false, LinkBehavior = LinkBehavior.HoverUnderline };
    private readonly CountBadge _changesCount = new();
    private readonly ListIcon _changesIcon = new();
    private readonly ToggleSwitch _advancedBox = new() { Text = "Advanced view" };
    /// <summary>When the count of active changes is read (off the UI thread).</summary>
    private readonly ChangeCountSchedule _countSchedule = new();
    /// <summary>"PoolWatch 1.2.0 is available. See what's new", while a newer release is out and update notices are on.</summary>
    private readonly LinkLabel _updateNotice = new() { AutoSize = true, UseMnemonic = false, Visible = false };
    private readonly Func<UpdateRelease?> _update;
    private UpdateRelease? _shownUpdate;
    /// <summary>The switch between the views and of the Advanced view's tabs, in the order that reads each once (made in the constructor, before anything reads it).</summary>
    private readonly ViewSwitch _switch;
    /// <summary>The Advanced view shows (false: the Simple view), as the switch has it.</summary>
    private bool IsAdvanced => _switch.Advanced;
    /// <summary>CI's UI run: the view the window is in (<see cref="IsAdvanced"/>), hidden or not.</summary>
    internal bool AdvancedView => IsAdvanced;
    /// <summary>When the Simple view's line and suggestions are next read: at most every <see cref="SimpleEvery"/>, on the clock that only goes forward.</summary>
    private Core.Model.Every _simpleRead = new(SimpleEvery);
    private static readonly TimeSpan SimpleEvery = TimeSpan.FromMinutes(1);

    private readonly PoolChart _chart = new() { Dock = DockStyle.Fill };
    private readonly Panel _pages = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel[] _detailsPages;
    private SuiteView Current => _switch.Current;
    // The Advanced view's top row: the graph with its 1 h / 6 h / 24 h choice, and beside it the growth and clear stats of
    // that window (the session's choice: it is not kept across starts).
    private readonly Panel _graphRow = new() { Dock = DockStyle.Fill };
    private readonly GrowthPanel _growth = new() { Dock = DockStyle.Right };
    private StatsWindow _window = StatsWindow.Default;
    /// <summary>The Advanced view's rows are the Services tab's (the tabs alone), not the graph over the tabs.</summary>
    private bool _servicesRows;

    // Pool causes: the merged list and the selected row's details. The list is drawn off screen and kept in step in place
    // (ListSync): its cells change while it shows.
    private readonly BufferedListView _causes = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
    private readonly CausesSplit _causesSplit = new() { Dock = DockStyle.Fill };
    /// <summary>The selected row's details, which scroll in a small window (built with the Pool causes page).</summary>
    private DetailsPane? _details;
    private readonly WrapLabel _detailTitle = new() { Dock = DockStyle.Top };
    /// <summary>What PoolWatch already does about the selected row ("Handled: the standby cache is emptied every hour, or at 8 GB."), in green, under its words.</summary>
    private readonly WrapLabel _detailHandled = new() { Dock = DockStyle.Bottom, Visible = false };
    private readonly TextBox _detailText = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, BackColor = SystemColors.Window, BorderStyle = BorderStyle.None };
    private readonly Button _openFolder = new() { Text = "Open report folder", AutoSize = true, Visible = false };
    private readonly Button _copySummary = new() { Text = "Copy summary", AutoSize = true, Visible = false };
    private readonly Button _exportReport = new() { Text = "Export report...", AutoSize = true };
    private readonly TagRankings _rankings = new();
    private List<CauseRow> _causeRows = [];
    private Dictionary<string, CauseRow> _causeByKey = new();
    private bool _causeSelectPending;
    private long _causesSamples = -1;
    /// <summary>The stats the Pool causes rows were built with, and for which window (the details say the same).</summary>
    private (StatsWindow Picked, GrowthWindow Stats)? _causesWindow;
    /// <summary>Which window the stats columns are for, on the right of the legend (it draws itself, as the other texts a refresh writes).</summary>
    private readonly PaintedLabel _causesNote = new(centerVertically: true) { ForeColor = SystemColors.GrayText, Anchor = AnchorStyles.Right };
    /// <summary>The column the owner sorted Pool causes by (-1: the list's own order), and which way.</summary>
    private int _sortColumn = -1;
    private bool _sortDescending, _sortChanged;

    // Services, and Tasks and startup apps: each tab builds itself and does its own work (ServicesTab, TasksTab); the
    // window only adds their pages and refreshes the one that shows.
    private readonly ServicesTab _servicesTab;
    private readonly TasksTab _tasksTab;

    private bool _repopulating;

    /// <param name="view">The view to open in, and where the owner's switch is kept; null (the CI UI test): the Simple view, and a switch is not kept.</param>
    /// <param name="update">The newer release to tell the owner about now, or null (read at each refresh: it can change without notice).</param>
    public MainForm(SetupContext context, ViewState? view, Func<UpdateRelease?> update)
    {
        _context = context;
        _engine = context.Engine;
        _analysis = context.Analysis;
        _actions = context.Actions;
        _view = view;
        _update = update;
        _tasksTab = new TasksTab(this, _tips, context);
        // An AI agent's answer applied from Services may have switched startup apps and tasks: that tab reads them again.
        _servicesTab = new ServicesTab(this, _tips, context, agentApplied: () => { _tasksTab.ReadAgain(); ChangesMade(); });
        _switch = new ViewSwitch(change => LayOutOnce(this, _advanced, change, FitGraphRow), ArrangeView, ReadView);
        Text = "AI Dev Companion";
        Icon = TrayIcons.App;
        Font = new Font("Segoe UI", 9f);
        BackColor = SystemColors.Window;
        StartPosition = FormStartPosition.CenterScreen;
        // About 1100 x 750 at 100%, scaled with the display (and never larger than the screen's working area).
        var want = LogicalToDeviceUnits(new Size(1100, 750));
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(Point.Empty, want);
        Size = new Size(Math.Min(want.Width, area.Width), Math.Min(want.Height, area.Height));
        MinimumSize = LogicalToDeviceUnits(new Size(760, 540));

        // Header.
        var clear = HeaderButton("Clear now", () => _actions.Guarded(this, "Clear cache", () => _actions.ClearCacheNow(this)));
        clear.MouseEnter += (_, _) => _tips.SetToolTip(clear, _actions.ClearCacheTip());
        var settings = HeaderButton("Settings", () => _actions.Guarded(this, "Settings", _context.Shell.ShowSettings), hideOnServiceTabs: true);
        _tips.SetToolTip(settings, "Detection thresholds, the automatic cache clear, what AI Dev Companion keeps on disk (records), redaction, and Start at logon.");
        _header.Controls.Add(_headerView);  // fill first, then the docked edge
        _header.Controls.Add(_buttons);
        _header.BackColor = SystemColors.Window;
        _header.Paint += (_, e) => { using var rule = new Pen(UiColors.Rule); e.Graphics.DrawLine(rule, 0, _header.Height - 1, _header.Width, _header.Height - 1); };

        // The Advanced view's body: the graph above the tabs. The Simple view lays itself out (SimpleView).
        _chart.HelpText = "Committed paged and non-paged pool: the figures Task Manager shows (Performance, Memory).";
        _growth.Width = S(250);
        _graphRow.Margin = Px(0, 0, 0, 8);
        _graphRow.Padding = Px(0, 0, 0, 0);
        _graphRow.Controls.Add(_growth);
        _chart.SpanPicked += w => SafeRefresh(() =>
        {
            _window = w;
            _chart.Span = w.Span;
            _causesSamples = -1;
            _statusSamples = -1;
            RefreshNow(force: true);
        });
        _chart.ShowRamChanged += on => _actions.Guarded(this, "Show RAM", () =>
        {
            _context.Live.Apply("Show RAM", s => s.ShowRam = on); // kept in the settings, so it stays as you left it
            _statusSamples = -1;
            RefreshNow(force: true);
        });
        _detailsPages = [CausesPage(), _servicesTab.Page, _tasksTab.Page];
        _pages.Controls.AddRange(_detailsPages);
        _advanced.Padding = Px(16, 12, 16, 4);
        _advanced.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var (graphRow, tabsRow) = AdvancedRows(servicesTab: false);
        _advanced.RowStyles.Add(graphRow);
        _advanced.RowStyles.Add(tabsRow);
        _advanced.Controls.Add(_graphRow, 0, 0);
        _advanced.Controls.Add(_pages, 0, 1);

        // The footer, the same in both views.
        _footer.Padding = Px(16, 8, 16, 8);
        _footer.BackColor = SystemColors.Window;
        _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _changesIcon.Size = new Size(S(16), S(16));
        _changesIcon.Margin = new Padding(0, S(4), S(6), 0);
        _footer.Paint += (_, e) => { using var rule = new Pen(UiColors.Rule); e.Graphics.DrawLine(rule, 0, 0, _footer.Width, 0); };
        _activeChanges.Margin = new Padding(0, S(4), S(6), 0);
        _activeChanges.LinkColor = UiColors.Accent;
        _activeChanges.LinkClicked += (_, _) => _actions.Guarded(this, "Active changes", _context.Shell.ShowActiveChanges);
        _tips.SetToolTip(_activeChanges, "What AI Dev Companion has changed on this PC and is still in effect, each with a way to put it back.");
        _changesCount.Margin = new Padding(0, S(3), 0, 0);
        _advancedBox.Margin = new Padding(0, S(1), 0, 0);
        _advancedBox.CheckedChanged += (_, _) =>
        {
            if (_advancedBox.Checked == IsAdvanced) return; // set by the window itself
            _view?.Remember(_advancedBox.Checked);
            SafeRefresh(() => SetView(_advancedBox.Checked));
        };
        _tips.SetToolTip(_advancedBox, "Show pool causes, detailed memory history and advanced settings.");
        _sidebar = new SuiteSidebar(OpenArea, S, _tips) { TabIndex = 0 };
        _sidebar.FitWidth(ClientSize.Width);
        _heading = new SuiteHeading(S, startup => SafeRefresh(() => _switch.Open(SuiteArea.Services, startup)));
        _overview = new OverviewPanel(S, OpenArea);
        _reports = new SuitePanel(S);
        void Report(string title, string description, Action action) =>
            _reports.AddLink(title, description, () => _actions.Guarded(this, title, action));
        Report("Since boot report", "Summarise memory use and activity since Windows started.", () => _actions.SinceBoot(this));
        Report("Open incident folder", "Review saved reports, evidence and timelines.", () => _actions.OpenIncidentFolder());
        Report("Copy latest summary", "Copy a summary of the most recent incident to the clipboard.", () => _actions.CopyLatestIncidentSummary(this));
        Report("Export report…", "Prepare a report to share. Redaction is on by default.", () => _actions.ExportReport(this, null));
        _updateNotice.Margin = new Padding(S(10), S(5), S(8), 0);
        _updateNotice.LinkClicked += (_, _) => _actions.Guarded(this, "Open the release page", () => { if (_shownUpdate is { } r) UiActions.OpenWebPage(r.PageUrl); });
        _tips.SetToolTip(_updateNotice, "Opens the release page on GitHub in your browser. You choose whether to download and install the app update.");
        _footer.Controls.Add(_changesIcon, 0, 0);
        _footer.Controls.Add(_activeChanges, 1, 0);
        _footer.Controls.Add(_changesCount, 2, 0);
        _footer.Controls.Add(_updateNotice, 3, 0);
        _footer.Controls.Add(_advancedBox, 4, 0);
        _footer.SizeChanged += (_, _) => FitUpdateNotice();
        _changesCount.SizeChanged += (_, _) => FitUpdateNotice();

        Controls.Add(_simple); // fill first, then the docked edges
        Controls.Add(_advanced);
        Controls.Add(_overview);
        Controls.Add(_reports);
        Controls.Add(_footer);
        Controls.Add(_header);
        Controls.Add(_heading);
        Controls.Add(_sidebar);
        _simple.ActionClicked += RunSuggestion;
        _simple.HideClicked += r =>
        {
            _context.Store.Dismiss(r.Key, Core.Model.Moment.Now());
            ReadSimpleNow();
        };
        _simple.FeatureClicked += c => _actions.Guarded(this, c.Link, () => OpenFeature(c));
        _simple.FeatureHidden += c =>
        {
            _context.Store.HideFeature(c.Key);
            ReadSimpleNow();
        };

        EnableCopy(_causes, CauseCopy);
        EnableTextCopy(_detailText);

        // Selection changes are debounced (a click deselects, then selects): the details are rebuilt once, after the burst.
        _causes.SelectedIndexChanged += (_, _) =>
        {
            if (_repopulating || _causeSelectPending) return;
            _causeSelectPending = true;
            BeginInvoke(() => { _causeSelectPending = false; SafeRefresh(ShowCauseDetails); SafeRefresh(PumpRankings); });
        };
        _causes.DoubleClick += (_, _) => { if (SelectedRow()?.Folder is { } d && Directory.Exists(d)) _actions.OpenIncidentFolder(d); };
        _causes.Resize += (_, _) => FitCauseColumns();
        _causes.ColumnClick += (_, e) => SafeRefresh(() => SortCausesBy(e.Column));
        _causes.HandleCreated += (_, _) => ListSort.SetArrow(_causes, _sortColumn, !_sortDescending);
        _openFolder.Click += (_, _) => { if (SelectedRow()?.Folder is { } d) _actions.OpenIncidentFolder(d); };
        _copySummary.Click += (_, _) => _actions.Guarded(this, "Copy summary", () => { if (SummaryOf(SelectedRow()) is { } text) _actions.Copy(text); });
        _exportReport.Click += (_, _) => _actions.Guarded(this, "Export report", () => _actions.ExportReport(this, SelectedRow()?.Folder));
        _tips.SetToolTip(_exportReport, "Zip the selected row's report (or the newest incident's) to share it. Redacted by default.");
        _timer.Tick += (_, _) => RefreshNow();
        VisibleChanged += (_, _) =>
        {
            if (Disposing) return; // the app is exiting: nothing to read or release
            if (Visible) { ReadFactsIfStale(); _countSchedule.Soon(); }
            else ReleaseWhileHidden();
            UpdateTimer();
        };
        Resize += (_, _) => { UpdateTimer(); LayoutHeader(); };
        // Back from Active changes (or anything else that may have put a change back): the count is read again, once.
        Activated += (_, _) => _countSchedule.Activated(Core.Model.Moment.Now());
        Load += (_, _) => { LayoutHeader(); FitCauseColumns(); };
        SetView(_view?.Advanced == true);
    }

    private int S(int logical) => LogicalToDeviceUnits(logical);
    private Padding Px(int l, int t, int r, int b) => new(S(l), S(t), S(r), S(b));

    private Button HeaderButton(string text, Action click, bool hideOnServiceTabs = false)
    {
        var b = HeaderButtonOf(text, S);
        b.Click += (_, _) => click();
        _buttons.Controls.Add(b);
        _headerButtons.Add(b);
        if (hideOnServiceTabs) _hideOnServiceTabs.Add(b);
        return b;
    }

    /// <summary>A button on the header's right, as the window makes it (and its layout test).</summary>
    internal static Button HeaderButtonOf(string text, Func<int, int> s) => new()
    {
        Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(s(10), s(4), s(10), s(4)), Margin = new Padding(s(8), 0, 0, 0),
        UseVisualStyleBackColor = true,
    };

    /// <summary>The header buttons of the view and tab shown now.</summary>
    private IEnumerable<Button> ShownButtons => _headerButtons.Where(b => !_hideOnServiceTabs.Contains(b) || SettingsShown(IsAdvanced, Current.PageIndex));

    /// <summary>
    /// Simple always has Settings, even after switching back from a compact Advanced tab.
    /// </summary>
    internal static bool SettingsShown(bool advanced, int tab) => !advanced || tab == 0;

    /// <summary>
    /// Shows the Advanced view (the graph with its 1 h / 6 h / 24 h choice and stats above the tabs, Clear now and Settings)
    /// or the Simple view (the tiles, the graph, the cards, Clear now and Settings), moving the one graph between them, with
    /// the view's header, in one layout of the window (<see cref="ArrangeView"/>), then reads the view's contents at once
    /// (<see cref="ReadView"/>). The Advanced view opens on the tab selected now; <see cref="ViewSwitch.ShowAdvanced"/>
    /// opens it on a chosen one.
    /// </summary>
    private void SetView(bool advanced) => _switch.Show(advanced);

    internal void ShowMemoryArea() => OpenArea(SuiteArea.Memory);

    private void OpenArea(SuiteArea area)
    {
        switch (area)
        {
            case SuiteArea.Storage: _actions.Guarded(this, "Storage Watch", _context.Shell.ShowStorageWatch); break;
            case SuiteArea.Changes: _actions.Guarded(this, "Active changes", _context.Shell.ShowActiveChanges); break;
            case SuiteArea.Settings: _actions.Guarded(this, "Settings", _context.Shell.ShowSettings); break;
            default: SafeRefresh(() => _switch.Open(area)); break;
        }
    }

    // Configure the destination before it becomes visible. No collector reads happen here.
    private void ArrangeView(SuiteView view)
    {
        _sidebar.Highlight(view.Area);
        _heading.Display(view);
        _header.Visible = view.ShowsGraph;
        _overview.Visible = view.Area == SuiteArea.Overview;
        _reports.Visible = view.Area == SuiteArea.Reports;
        if (view.PageIndex == 2) _tasksTab.ShowProcesses(view.Processes);
        if (view.ShowsDetails)
        {
            LayoutAdvancedRows();
            for (int i = 0; i < _detailsPages.Length; i++)
                _detailsPages[i].Visible = i == view.PageIndex;
        }
        if (view.ShowsGraph)
        {
            if (view.Advanced)
            {
                _chart.Margin = Px(0, 0, 12, 0);
                _graphRow.Controls.Add(_chart);
                _chart.BringToFront();
                _chart.Span = _window.Span;
                _chart.SpanBox.SelectedIndex = StatsWindow.All.ToList().IndexOf(_window);
                _chart.SpanOption = true;
                _chart.RamOption = true;
                _chart.ShowRam = _context.Live.Running.ShowRam;
            }
            else
            {
                _simple.SetChart(_chart);
                _chart.Span = PoolChart.SimpleSpan;
                _chart.SpanOption = false;
                _chart.RamOption = false;
            }
        }
        _advanced.Visible = view.ShowsDetails;
        _simple.Visible = view.ShowsGraph && !view.Advanced;
        _advancedBox.Checked = view.Advanced;
        HeaderHeight();
    }

    /// <summary>The view just shown, read once (the Simple view's line and suggestions too, whenever they were last read).</summary>
    private void ReadView()
    {
        _simpleRead = new(SimpleEvery);
        RefreshNow(force: true);
    }

    /// <summary>
    /// One layout of the window for a change of view, of the Advanced view's rows and of the header together (a switch
    /// between the full header and the smaller one moves everything under it). The window and the Advanced view wait
    /// while <paramref name="change"/> runs; then the window docks its parts at their final sizes, <paramref name="afterDock"/>
    /// fits what depends on them (the graph's row, measured at the width the view gives it,
    /// <see cref="FitGraphRow(TableLayoutPanel, Control, PoolChart, GrowthPanel, bool)"/>), and the Advanced view lays out
    /// once. Laid out one change at a time, a switch between Pool causes or the Simple view and the Services tabs laid the
    /// whole view out twice: the view or its rows, then again for the header's new height.
    /// </summary>
    internal static void LayOutOnce(Control window, Control advanced, Action change, Action afterDock)
    {
        window.SuspendLayout();
        advanced.SuspendLayout();
        try { change(); }
        finally
        {
            try
            {
                window.ResumeLayout(true);
                afterDock();
            }
            finally { advanced.ResumeLayout(true); }
        }
    }

    /// <summary>
    /// The Advanced view's rows: the graph with its stats over the tabs (36% and 64%), or, on the Services tab, the tabs
    /// alone: picking services needs the list's rows more than the graph, which is back on Pool causes.
    /// </summary>
    internal static (RowStyle Graph, RowStyle Tabs) AdvancedRows(bool servicesTab) => servicesTab
        ? (new RowStyle(SizeType.Absolute, 0), new RowStyle(SizeType.Percent, 100))
        : (new RowStyle(SizeType.Percent, 36), new RowStyle(SizeType.Percent, 64));

    /// <summary>The rows as the tab picked now wants them (<see cref="AdvancedRows"/>; Tasks and startup apps as Services).</summary>
    private void LayoutAdvancedRows()
    {
        bool services = Current.PageIndex >= 1;
        if (services == _servicesRows) return;
        _servicesRows = services;
        var (graph, tabs) = AdvancedRows(services);
        _advanced.SuspendLayout();
        _advanced.RowStyles[0] = graph;
        _advanced.RowStyles[1] = tabs;
        _graphRow.Visible = !services;
        _advanced.ResumeLayout(true);
    }

    /// <summary>
    /// A suggestion can request detailed pool causes or a service page. Only pool causes changes the saved view.
    /// </summary>
    public void ShowAdvanced(int tab)
    {
        if (tab == 0) _view?.Remember(true);
        _switch.FollowSuggestion(tab);
    }

    /// <summary>Switches the open window to the Simple or the Advanced view (setup run again chose one); kept like the switch.</summary>
    public void ShowView(bool advanced)
    {
        _view?.Remember(advanced);
        if (IsAdvanced != advanced) SetView(advanced);
    }

    /// <summary>
    /// The tray's token-leak notice was clicked, with the window showing: the guard as this view offers it
    /// (<see cref="TokenGuardOfferIn"/>). The Simple view's cards are read again now (one offers the guard while the leak is
    /// found and the guard is off); the Advanced view has no card, so Settings opens over it, at the guard's switch. A
    /// window already open over it is left as it is. Nothing is turned on.
    /// </summary>
    public void ShowTokenGuardOffer()
    {
        if (IsDisposed || !Visible || OwnedForms.Any(f => f.Visible)) return;
        if (TokenGuardOfferIn(IsAdvanced) == TokenGuardOffer.Settings) _actions.Guarded(this, "Settings", _context.Shell.ShowSettings);
        // Simple already refreshed its cards when the gate selected Memory.
    }

    /// <summary>Where a view offers the token-leak guard: the Simple view as a card, the Advanced view in Settings (its switch and hint).</summary>
    internal static TokenGuardOffer TokenGuardOfferIn(bool advanced) => advanced ? TokenGuardOffer.Settings : TokenGuardOffer.Card;

    /// <summary>
    /// The header for the view and tab shown now (<see cref="LayoutHeader(Panel, PoolHeaderView, FlowLayoutPanel, IReadOnlyList{Button}, int, bool, int)"/>),
    /// then the Advanced view's graph row, which keeps its room under it (<see cref="FitGraphRow(TableLayoutPanel, Control, PoolChart, GrowthPanel, bool)"/>).
    /// </summary>
    private void LayoutHeader()
    {
        if (_buttons.Controls.Count == 0) return;
        _sidebar.FitWidth(ClientSize.Width);
        HeaderHeight();
        FitGraphRow();
    }

    /// <summary>
    /// A change of display scaling (another monitor, or the scaling setting): once the base handler has scaled the
    /// window's fonts and sizes, the header and the graph's row are laid out again at the new scaling, whatever the order
    /// of the window's Resize and that scaling. A sample lays the header out only when one of its texts changed.
    /// </summary>
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        LayoutHeader();
    }

    /// <summary>The header's buttons and height for the view and tab shown now (the graph's row is fitted after the window docks).</summary>
    private void HeaderHeight()
    {
        if (_buttons.Controls.Count == 0 || !Current.ShowsGraph) return;
        bool settings = SettingsShown(IsAdvanced, Current.PageIndex);
        foreach (var b in _hideOnServiceTabs) if (b.Visible != settings) b.Visible = settings;
        LayoutHeader(_header, _headerView, _buttons, ShownButtons.ToList(), ClientSize.Width - _sidebar.Width, IsAdvanced, Current.PageIndex);
    }

    /// <summary>
    /// The header's layout at the window's client width (the window, and its layout test with the same controls): its
    /// height follows its facts (one row, or two on a narrow window) and the buttons shown. On a tab after Pool causes (the
    /// services' lists) it is the smaller header, as the design has it there; so it is in the Advanced view on a window too
    /// narrow for the full facts in one row, where two rows would leave the graph and Pool causes too little room.
    /// </summary>
    internal static void LayoutHeader(Panel header, PoolHeaderView view, FlowLayoutPanel buttons, IReadOnlyList<Button> shown, int clientWidth, bool advanced, int tab)
    {
        int S(int logical) => header.LogicalToDeviceUnits(logical);
        int btnH = shown.Max(b => b.GetPreferredSize(Size.Empty).Height + b.Margin.Vertical);
        int btnW = shown.Sum(b => b.GetPreferredSize(Size.Empty).Width + b.Margin.Horizontal) + S(16);
        int factsW = Math.Max(S(200), clientWidth - S(24) - S(20) - btnW); // the padding's sides are the same in both headers
        bool compact = CompactHeader(advanced, tab, view.FitsOneRow(factsW, compact: false));
        view.Compact = compact;
        header.Padding = compact ? new Padding(S(24), S(10), S(20), S(10)) : new Padding(S(24), S(14), S(20), S(14));
        int inner = Math.Max(view.NeededHeight(factsW), btnH);
        buttons.Padding = new Padding(S(16), Math.Max(0, (inner - btnH) / 2), 0, 0);
        int h = inner + header.Padding.Vertical;
        if (header.Height != h) header.Height = h;
    }

    /// <summary>
    /// The smaller header: in the Advanced view on any tab but Pool causes (the first), and on Pool causes too when the full
    /// facts do not fit in one row (<paramref name="fullFitsOneRow"/>).
    /// </summary>
    internal static bool CompactHeader(bool advanced, int tab, bool fullFitsOneRow = true) => advanced && (tab > 0 || !fullFitsOneRow);

    /// <summary>The graph's row as the window has it now (<see cref="FitGraphRow(TableLayoutPanel, Control, PoolChart, GrowthPanel, bool)"/>).</summary>
    private void FitGraphRow()
    {
        if (Current.ShowsGraph && IsAdvanced) FitGraphRow(_advanced, _graphRow, _chart, _growth, servicesRows: _servicesRows);
    }

    /// <summary>
    /// On Pool causes the graph's row keeps its share of the height (<see cref="AdvancedRows"/>), but never less than the
    /// graph needs to draw its plot (<see cref="PoolChart.NeededHeight"/>) and the stats beside it need for every row
    /// (<see cref="GrowthPanel.RowsHeight"/>): on a small window the tabs below give up the difference. The Services tabs'
    /// rows are left as they are. The graph is measured at the width the view's one column gives its row: in a switch the
    /// view has not laid out yet (<see cref="LayOutOnce"/>), and the row can still have the width it had before (the window
    /// resized on another tab or in the Simple view), so it is given that width first. The view's one layout then keeps it.
    /// </summary>
    internal static void FitGraphRow(TableLayoutPanel advanced, Control graphRow, PoolChart chart, GrowthPanel growth, bool servicesRows)
    {
        if (servicesRows || advanced.RowStyles.Count < 2) return;
        int width = advanced.ClientSize.Width - advanced.Padding.Horizontal - graphRow.Margin.Horizontal;
        if (width > 0 && graphRow.Width != width) graphRow.Width = width;
        int available = advanced.ClientSize.Height - advanced.Padding.Vertical;
        var row = GraphRow(available, Math.Max(chart.NeededHeight, growth.RowsHeight) + graphRow.Margin.Vertical);
        var now = advanced.RowStyles[0];
        if (now.SizeType == row.SizeType && Math.Abs(now.Height - row.Height) < 0.5f) return;
        advanced.RowStyles[0] = row;
    }

    /// <summary>
    /// The graph's row out of <paramref name="available"/> pixels: its share (<see cref="AdvancedRows"/>) when that is at
    /// least <paramref name="need"/>, else <paramref name="need"/> (all there is, at most). Pure.
    /// </summary>
    internal static RowStyle GraphRow(int available, int need)
    {
        var (share, _) = AdvancedRows(servicesTab: false);
        return available * share.Height / 100 >= need ? share : new RowStyle(SizeType.Absolute, Math.Max(0, Math.Min(need, available)));
    }

    private static readonly TimeSpan OwnClearSaidFor = TimeSpan.FromMinutes(10);

    /// <summary>
    /// What PoolWatch's own clear freed, for the status line, while it is at most <see cref="OwnClearSaidFor"/> old on the
    /// clock that only goes forward (<see cref="ChartClear.TickMs"/> to <paramref name="now"/>); null after that, or without one.
    /// </summary>
    internal static string? RecentOwnClear(ChartClear? clear, Core.Model.Moment now) =>
        clear is { } c && now.Ms - c.TickMs <= (long)OwnClearSaidFor.TotalMilliseconds ? c.Result : null;

    /// <summary>
    /// The header, calm on purpose: its facts (<see cref="HeaderText"/>: the pool now, its trend, the next clear and the
    /// last one's result), and a note only when there is something to watch (<see cref="HeaderNote"/>). Over the trend, the
    /// fuller status sentence; over the next clear, the whole line about clearing.
    /// </summary>
    private void UpdateHeader(TrayState state)
    {
        var at = Core.Model.Moment.Now();
        var now = at.Utc;
        var t = UiData.Totals(_analysis);
        var lead = PoolCauses.Lead(_analysis, _rankings, _engine.Services, t.Held, out _leadTag);
        string? busiest = UiData.SaturatedBusiest(_analysis);
        string? ownClear = RecentOwnClear(t.Clear, at);
        var s = PoolStatusLine.Describe(t.Total, t.Held, t.Change10Min, t.ChangeHour, lead, busiest, ownClear, UiData.NextClearContext(_analysis));
        _statusKind = s.Kind;
        var (note, tone) = HeaderNote(lead, busiest, s.Kind, state);
        var cache = _analysis.Diagnostics.Cache;
        var facts = HeaderText.Of(t, UiData.Latest(_analysis), cache.Next(at), cache.History(), _engine.Settings.AutoClearEveryHours, now, note, tone);
        // The header is laid out again only when a text it is measured from changed: nothing else a sample changes moves
        // it (a resize and a switch of view or tab lay it out themselves). The graph's row still follows the graph's own
        // needs, which a sample can change (a clear coming into its window, Show RAM).
        if (_headerView.Show(facts, s.Text, UiData.NextClearLine(_analysis))) LayoutHeader();
        else FitGraphRow();
    }

    /// <summary>A tag's growth is said in the note from this much (it rounds to at least 1 MB).</summary>
    private const long LeastNoted = 512L << 10;

    /// <summary>
    /// The header's one note, and its colour (the pool's state, <paramref name="state"/>: red only for a real risk): a
    /// likely cause PoolWatch is sure of ("PoolWatch is keeping an eye on Stream Deck.") or a tag that grew while the total
    /// held, a saturated PC, and where to look while the pool's state is amber or red and nothing else says why. Null when
    /// there is nothing to watch. The header follows the pool's state alone: the token-leak guard's amber is said by the
    /// tray icon's tooltip and menu (<see cref="GuardTray"/>).
    /// </summary>
    internal static (string? Note, HeaderTone Tone) HeaderNote(PoolStatusLead? lead, string? saturatedBusiest, PoolStatusKind kind, TrayState state)
    {
        var parts = new List<string>();
        if (lead is { Cause: { Length: > 0 } } && PoolStatusLine.CauseSentence(lead.Cause, lead.Confidence) is { Length: > 0 } cause) parts.Add(cause.Trim());
        else if (kind == PoolStatusKind.TagGrowing && lead is { Growth: >= LeastNoted } grew)
            parts.Add($"{char.ToUpperInvariant(grew.What[0])}{grew.What[1..]} grew {PlainWords.Amount(grew.Growth)} in {PlainWords.Span(grew.Over)}.");
        if (saturatedBusiest is not null)
            parts.Add(saturatedBusiest.Length > 0 ? $"Your PC is saturated; busiest: {saturatedBusiest}." : "Your PC is saturated: every core is busy.");
        if (parts.Count == 0 && state != TrayState.Green)
            parts.Add((state == TrayState.Red ? "AI Dev Companion sees a real risk." : "AI Dev Companion is watching something that grew.") + " Pool causes in the Advanced view has the details.");
        var tone = state switch
        {
            TrayState.Red => HeaderTone.Risk,
            TrayState.Amber => HeaderTone.Watch,
            _ => saturatedBusiest is not null ? HeaderTone.Watch : HeaderTone.Calm,
        };
        return (parts.Count == 0 ? null : string.Join(" ", parts), tone);
    }

    // ---------------------------------------------------------------- Simple view

    /// <summary>
    /// The Simple view's tiles (over the graph's own 6 hours) and its cards, read at most once a minute while it shows
    /// (from memory and the cached facts: nothing is scanned), and at once after a card's button or Hide. The token-leak
    /// watch looks in at the same time.
    /// </summary>
    private void ReadSimple(bool force)
    {
        var at = Core.Model.Moment.Now();
        if (!force && !_simpleRead.IsDue(at)) return;
        _simpleRead.NextIn(at, SimpleEvery);
        _simple.ShowTiles(TileText.Of(GrowthOf(PoolChart.SimpleSpan), UiData.MemoryNow(_analysis)));
        WatchTokenLeak();
        _simple.ShowCards(_context.Suggestions(), Discovery.Shown(_context.Store.HiddenFeatures));
    }

    /// <summary>
    /// The token-leak watch (<see cref="RecommendationActions.WatchTokenLeak"/>): a check it starts runs in the background
    /// (it changes nothing), and when it ends the cards are read again, so the guard is offered once the leak shows. It runs
    /// from the refresh and from events, outside <see cref="SafeRefresh"/>: anything that goes wrong is logged here, never
    /// left to WinForms' error dialog.
    /// </summary>
    private async void WatchTokenLeak()
    {
        try
        {
            // Only where the check could run at all (the cached facts say so), the rules' inputs are gathered.
            if (_context.Probe.Last?.TokenLeak != Core.Setup.TokenLeakStatus.NeedsTest) return;
            if (_context.Recommendations.WatchTokenLeak(_context.Inputs()) is not { } check) return;
            await check;
            if (!IsDisposed && Visible)
            {
                if (Current.Area == SuiteArea.Overview) RefreshNow();
                else ReadSimpleNow();
            }
        }
        catch (Exception ex)
        {
            try { _engine.Log.Info("the token-leak watch did not finish: " + ex.Message); } catch { }
        }
    }

    /// <summary>A feature card's link: Pool causes or Services in the Advanced view (<see cref="FeatureTab"/>), or how Mark works.</summary>
    private void OpenFeature(DiscoveryCard card)
    {
        if (FeatureTab(card.Id) is { } tab) ShowAdvanced(tab);
        else MessageBox.Show(this, Discovery.MarkHowTo(_engine.Settings.MarkHotkey is { Length: > 0 } keys ? keys : null), "AI Dev Companion: mark a slow moment");
    }

    /// <summary>The Advanced view's tab a feature card opens (0 Pool causes, 1 Services); null for one that explains instead (Mark).</summary>
    internal static int? FeatureTab(DiscoveryId id) => id switch
    {
        DiscoveryId.PoolCauses => 0,
        DiscoveryId.Services => 1,
        _ => null,
    };

    private void ReadSimpleNow()
    {
        if (Current.ShowsGraph && !IsAdvanced) RefreshNow(force: true);
    }

    /// <summary>A suggestion's button: its change runs off the UI thread (RecommendationActions), then its answer shows on the card.</summary>
    private async void RunSuggestion(Recommendation r)
    {
        var (ok, message) = await _context.Recommendations.Run(r, this);
        if (IsDisposed) return;
        ChangesMade();
        _simple.ShowOutcome(r, ok, message);
        ReadSimpleNow();
    }

    /// <summary>
    /// The window became visible: the PC's facts are read again when they are old or Windows was updated, in the
    /// background; then the token-leak watch looks at them (a Windows update is when it checks again).
    /// </summary>
    private async void ReadFactsIfStale()
    {
        bool scanned = false;
        if (_context.Probe.Stale())
        {
            try { await _context.Probe.ScanAsync(); }
            catch (Exception ex) { _engine.Log.Info("the PC's facts were not read: " + ex.Message); return; }
            scanned = true;
        }
        if (IsDisposed) return;
        WatchTokenLeak();
        if (scanned && !IsAdvanced) ReadSimpleNow();
    }

    /// <summary>
    /// The window hid. It drops the data it can work out again, and PoolWatch's own memory is given back at the next
    /// sample. This includes the tag rankings, the Pool causes rows and their report texts, and the graph's points,
    /// clears and RAM columns (with Show RAM on in the Advanced view). The first refresh with the graph visible reads
    /// its data again, even without a new sample. The first refresh after showing the window also reads the header.
    /// The window drops the Tasks and startup apps rows with
    /// what each costs, the list's own rows and the detail panel's text, all worked out again from the tasks and startup
    /// apps as read when that tab next shows (a read that ends while the window is hidden works out none). What a refresh
    /// does not rebuild stays: the Services list (read again only after a change, Refresh or a change of PoolWatch's record,
    /// and it holds the owner's ticks), the tasks and startup apps as read (every 5 minutes while their tab shows), the
    /// Simple view's cards (made again only when what they say changes) and the short texts of the header and the tiles.
    /// A released tag's row then has no summary to copy.
    /// </summary>
    private void ReleaseWhileHidden()
    {
        _chart.Release();
        _statusSamples = -1;
        _tasksTab.Release();
        _rankings.Clear();
        _causeRows = [];
        _causeByKey = new();
        _causesWindow = null;
        _growthRead = null;
        _rankTags = [];
        _knownIssues = null;
        _reportText.Clear();
        _liveText.Clear();
        _detailText.Clear();
        _textItems.Clear();
        if (_syncs.TryGetValue(_causes, out var sync)) sync.Clear();
        _listSignature.Remove(_causes);
        _causesSamples = -1;
        _engine.ReleaseMemory();
    }

    /// <summary>What the Pool causes rankings hold now, for PoolWatch's own cost report (any thread).</summary>
    internal TagRankings Rankings => _rankings;

    // ---------------------------------------------------------------- Pool causes

    private Panel CausesPage()
    {
        var widths = CauseColumnWidths(_causes.Font, S);
        for (int i = 0; i < PoolCauses.Columns.Length; i++) _causes.Columns.Add(PoolCauses.Columns[i], widths[i]);
        _causes.FontChanged += (_, _) => FitCauseColumns(); // another display's scaling: the Impact column keeps room for its words
        // The Impact column draws its meter (owner draw for it alone); every other cell is the list's own.
        _causes.OwnerDraw = true;
        _causes.DrawColumnHeader += (_, e) => e.DrawDefault = true;
        _causes.DrawItem += (_, _) => { }; // the cells draw themselves (DrawSubItem)
        _causes.DrawSubItem += (_, e) => DrawCauseCell(e);
        _causesSplit.Panel1.Controls.Add(_causes); // fill first, then the legend above it
        _causesSplit.Panel1.Controls.Add(Legend());
        // The details: the title, the words, what PoolWatch already does about it (green) under them, and the actions on the right.
        _detailTitle.Font = new Font("Segoe UI Semibold", 10f);
        _detailTitle.Padding = Px(4, 8, 4, 2);
        _detailHandled.Font = new Font("Segoe UI", 9f);
        _detailHandled.Padding = Px(4, 6, 4, 4);
        _detailText.Font = new Font("Segoe UI", 9.5f);
        _detailText.BackColor = UiColors.Panel;
        _causesSplit.Panel2.Padding = Px(4, 0, 4, 4);
        _causesSplit.Panel2.BackColor = UiColors.Panel;
        var details = LayDetails(_causesSplit.Panel2, _detailTitle, _detailText, _detailHandled, DetailActions(S, _openFolder, _copySummary, _exportReport));
        _details = details;
        _causesSplit.SplitterWidth = S(6);
        _causesSplit.List = _causes;
        _causesSplit.DetailsLeast = () => _causesSplit.Panel2.Padding.Vertical + details.TitleLine;
        var page = new Panel { Dock = DockStyle.Fill, Text = "Pool causes", Padding = Px(4, 4, 4, 4) };
        page.Controls.Add(_causesSplit);
        return page;
    }

    /// <summary>
    /// The Pool causes details' actions (<paramref name="s"/> scales logical pixels), stacked down the right of the details
    /// in one column, 8 px in and 6 px apart. Where the details are shorter than the column, they scroll (<see cref="DetailsPane"/>).
    /// </summary>
    internal static FlowLayoutPanel DetailActions(Func<int, int> s, params Button[] buttons)
    {
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Padding = new Padding(s(8), s(8), s(4), 0), BackColor = UiColors.Panel,
        };
        foreach (var b in buttons)
        {
            b.Margin = new Padding(0, 0, 0, s(6));
            b.UseVisualStyleBackColor = true;
            actions.Controls.Add(b);
        }
        return actions;
    }

    /// <summary>
    /// The Pool causes details in the design's order, on a pane that fills <paramref name="panel"/> and scrolls where it is
    /// shorter than they need (<see cref="DetailsPane"/>): the title on top, the plain explanation, then the line about what
    /// PoolWatch already does about it ("Handled: ...") under it, and the actions down the right.
    /// </summary>
    internal static DetailsPane LayDetails(Control panel, WrapLabel title, Control words, WrapLabel handled, Control actions)
    {
        var pane = new DetailsPane(title, words, handled, actions) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        panel.Controls.Add(pane);
        return pane;
    }

    /// <summary>
    /// A Pool causes cell: the list's own drawing, except the Impact column, whose meter is drawn in the level's colour on
    /// the row's colour (or the selection's, as the list draws it: the highlight while the list has the focus, grey without).
    /// </summary>
    private void DrawCauseCell(DrawListViewSubItemEventArgs e)
    {
        if (e.ColumnIndex != PoolCauses.ImpactColumn || e.Item is not { } item || e.SubItem is not { } cell) { e.DrawDefault = true; return; }
        bool selected = item.Selected, focused = _causes.Focused;
        var back = selected ? (focused ? SystemColors.Highlight : SystemColors.Control) : item.BackColor;
        var fore = selected && focused ? SystemColors.HighlightText : item.ForeColor;
        ImpactScale.DrawCell(e.Graphics, e.Bounds, cell.Text, _causes.Font, back, fore);
    }

    /// <summary>What the row colours mean (the tones PoolCauses gives each row), and on the right which window the stats columns are for.</summary>
    private Control Legend()
    {
        _tips.SetToolTip(_causesNote, WindowNoteTip);
        SetCausesNote(GrowthText.WindowNote(_window));
        return Legend(S, _causesNote);
    }

    /// <summary>
    /// The legend as the window builds it (and its layout test; <paramref name="s"/> scales logical pixels): the row
    /// colours' chips, which wrap, and <paramref name="note"/> on the right.
    /// </summary>
    internal static Control Legend(Func<int, int> s, Control note)
    {
        Padding Px(int l, int t, int r, int b) => new(s(l), s(t), s(r), s(b));
        var chips = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty, Dock = DockStyle.Fill };
        Label Chip(string text, Color back) => new() { Text = text, AutoSize = true, BackColor = back, Padding = Px(6, 2, 6, 2), Margin = Px(0, 0, 8, 2) };
        chips.Controls.AddRange([
            Chip("Pink: an open incident, or an alert", AlertBack),
            Chip("Yellow: growing or held now, or a warning", WarningBack),
            new Label { Text = "No colour: earlier, or for information", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = Px(0, 2, 0, 2) },
        ]);
        var legend = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Padding = Px(0, 0, 0, 4) };
        legend.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        legend.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        note.Margin = Px(12, 2, 0, 2);
        legend.Controls.Add(chips, 0, 0);
        legend.Controls.Add(note, 1, 0);
        return legend;
    }

    /// <summary>The note's tooltip: which rows follow the graph's window, and what the others show.</summary>
    internal const string WindowNoteTip = "These four columns follow the window chosen on the graph (1 h, 6 h or 24 h) for the tags growing or held now " +
        "and their open incidents. Other rows show their own figures: what a process's pool charge rose by, what an earlier incident grew, and what " +
        "a clear or a release freed.";

    /// <summary>The legend's note, sized to its text (set only when it changed).</summary>
    private void SetCausesNote(string text)
    {
        if (_causesNote.Text == text) return;
        _causesNote.Text = text;
        _causesNote.Size = CausesNoteSize(text, _causesNote.Font, S);
    }

    /// <summary>The legend's note's size for <paramref name="text"/>: one line of it in <paramref name="font"/> (and the window's layout test).</summary>
    internal static Size CausesNoteSize(string text, Font font, Func<int, int> s)
    {
        var size = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        return new Size(size.Width + s(2), size.Height + s(4));
    }

    /// <summary>The legend's note as shown (tests, CI).</summary>
    internal string CausesNote => _causesNote.Text;

    /// <summary>
    /// Pool causes' column widths as the list opens, in device pixels (<paramref name="s"/> scales logical ones): the
    /// design's, with the Impact column wide enough for its meter and every level's word in the list's
    /// <paramref name="font"/> (<see cref="ImpactScale.ColumnWidth"/>), so "Medium" is never cut to "Med...".
    /// </summary>
    internal static int[] CauseColumnWidths(Font font, Func<int, int> s)
    {
        int[] logical = [300, 150, 76, 82, 90, 200, 112, 96, 100];
        var widths = logical.Select(s).ToArray();
        widths[PoolCauses.ImpactColumn] = ImpactScale.ColumnWidth(font, widths[PoolCauses.ImpactColumn]);
        return widths;
    }

    /// <summary>
    /// The fixed columns keep their width (the Impact column at least as wide as its words need in the list's font, which
    /// changes with the display's scaling); "What is growing" and "Likely cause" share the rest.
    /// </summary>
    private void FitCauseColumns()
    {
        if (_causes.Columns.Count < PoolCauses.Columns.Length || _causes.ClientSize.Width <= 0) return;
        var impact = _causes.Columns[PoolCauses.ImpactColumn];
        if (ImpactScale.ColumnWidth(_causes.Font, 0) is var need && impact.Width < need) impact.Width = need;
        int fixedW = 0;
        for (int c = 1; c < PoolCauses.Columns.Length; c++) if (c != PoolCauses.CauseColumn) fixedW += _causes.Columns[c].Width;
        int rest = _causes.ClientSize.Width - fixedW - S(4);
        int what = Math.Max(S(180), rest * 60 / 100), cause = Math.Max(S(120), rest - what);
        if (_causes.Columns[0].Width != what) _causes.Columns[0].Width = what;
        if (_causes.Columns[PoolCauses.CauseColumn].Width != cause) _causes.Columns[PoolCauses.CauseColumn].Width = cause;
    }

    /// <summary>
    /// A click on a column header sorts Pool causes by it; a second click on the same column turns the order round. The
    /// order applies at once, also with a row selected (it stays selected), and every refresh after keeps it.
    /// </summary>
    private void SortCausesBy(int column)
    {
        (_sortColumn, _sortDescending) = PoolCausesSort.Click((_sortColumn, _sortDescending), column);
        _sortChanged = true;
        RefreshCauses(force: true);
        ListSort.SetArrow(_causes, _sortColumn, !_sortDescending);
    }

    /// <summary>The column Pool causes is sorted by (-1 for none) and whether it is descending (tests, CI).</summary>
    internal (int Column, bool Descending) CausesSort => (_sortColumn, _sortDescending);

    private CauseRow? SelectedRow() =>
        _causes.SelectedItems.Count > 0 && _causes.SelectedItems[0].Tag is string key ? _causeByKey.GetValueOrDefault(key) : null;

    private static readonly Color AlertBack = Color.MistyRose, WarningBack = Color.FromArgb(255, 248, 214);

    private void RefreshCauses(bool force)
    {
        if (!force && _engine.SampleCount == _causesSamples)
        {
            // The list only changes with a new sample; the selected tag's ranking has its own 30 s clock.
            if (SelectedRow() is { Kind: CauseKind.Tag }) ShowCauseDetails();
            return;
        }
        _causesSamples = _engine.SampleCount;
        var picked = _window;
        var stats = GrowthOf(picked.Span);
        _causesWindow = (picked, stats);
        var rows = PoolCauses.Build(_analysis, _engine, _rankings, stats);
        _causeRows = _sortColumn >= 0 ? PoolCausesSort.Sort(rows, _sortColumn, _sortDescending) : rows;
        string note = GrowthText.WindowNote(picked);
        SetCausesNote(note);
        _rankTags = PoolCauses.TagsToRank(_causeRows);
        _causeByKey = _causeRows.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
        var items = _causeRows.GroupBy(r => r.Key).Select(g => g.First()).Select(r =>
        {
            var it = new ListViewItem(r.Cells) { Tag = r.Key };
            if (r.Tone == RowTone.Alert) it.BackColor = AlertBack;
            else if (r.Tone == RowTone.Warning) it.BackColor = WarningBack;
            return it;
        }).ToList();
        Update(_causes, items, forceOrder: _sortChanged);
        _sortChanged = false;
        _causesSplit.Fit(); // the list's first rows: it keeps room for one where the window is small
        ShowCauseDetails();
    }

    private void ShowCauseDetails()
    {
        var row = SelectedRow();
        _details?.ShowRow(DetailsPane.KeyOf(row?.Key, _causeRows.Count)); // another row's details (or text without a row) open at their top
        ShowHandled(row is null ? null : PoolCauses.Handled(row, HandledNow()));
        var copy = row is null ? null : CauseCopy(row.Key);
        var (summary, folder) = DetailActions(row is not null, copy?.Summary is not null, copy?.Evidence, row?.Folder, Directory.Exists);
        if (_copySummary.Visible != summary) _copySummary.Visible = summary;
        if (_openFolder.Visible != folder) _openFolder.Visible = folder;
        if (row is null)
        {
            if (_causeRows.Count == 0)
            {
                SetTitle("Nothing stands out right now");
                SetText(_detailText, "No pool tag is growing, no incident is open, and no process is piling up handles or pool. When something grows, " +
                    "it is listed here with what it grew, what AI Dev Companion's own clears freed of it, how fast it grows, the likely cause and how sure AI Dev Companion is.", DetailsPane.NothingListed);
            }
            else
            {
                SetTitle("Select a row to see its details");
                SetText(_detailText, "", DetailsPane.NoneSelected);
            }
            return;
        }
        SetTitle(row.Title);
        string text = row.Kind switch
        {
            CauseKind.Incident => WindowSentence(row.Tag) is { } said ? said + "\r\n\r\n" + IncidentDetails(row) : IncidentDetails(row),
            CauseKind.Tag => TagDetails(row),
            CauseKind.Process => ProcessDetails(row),
            _ => FindingDetails(row),
        };
        if (row.Kind is CauseKind.Incident or CauseKind.Tag && row.Tag is { } tag && KnownIssueNotes(tag) is { Length: > 0 } notes)
            text += "\r\n\r\n" + notes;
        SetText(_detailText, text, row.Key);
    }

    /// <summary>
    /// Which of the details' actions show besides Export report, which is always there: Copy summary when the selected
    /// row has a summary or evidence to copy, Open report folder once the row's report folder exists; neither without a
    /// row. USER-GUIDE.md says the same.
    /// </summary>
    internal static (bool CopySummary, bool OpenFolder) DetailActions(bool rowSelected, bool hasSummary, string? evidence, string? folder, Func<string, bool> folderExists) =>
        (rowSelected && (hasSummary || evidence is not null), rowSelected && folder is { } f && folderExists(f));

    private void SetTitle(string text) { if (_detailTitle.Text != text) _detailTitle.Text = text; }

    /// <summary>The details' green line: what PoolWatch already does about the row (grey when it would but is off); hidden for none.</summary>
    private void ShowHandled((string Text, bool Done)? handled)
    {
        string text = handled?.Text ?? "";
        var color = handled is { Done: true } ? (UiColors.HighContrast ? SystemColors.WindowText : UiColors.Good) : UiColors.Secondary;
        if (_detailHandled.Text != text) _detailHandled.Text = text;
        if (_detailHandled.ForeColor != color) _detailHandled.ForeColor = color;
        if (_detailHandled.Visible != text.Length > 0) _detailHandled.Visible = text.Length > 0;
    }

    /// <summary>What PoolWatch does now that can handle a row: the automatic clear's rules, and whether the token-leak guard is working.</summary>
    private HandledBy HandledNow()
    {
        var s = _engine.Settings;
        return new HandledBy(HandledBy.ScheduleOf(s.AutoClearEnabled, s.AutoClearEveryHours, s.AutoClearPoolGb),
            s.TokenGuardEnabled && _analysis.Diagnostics.Guard.LiveTimeout == 0);
    }

    /// <summary>What Copy summary copies for a row: its summary (an incident's report, a tag's suspects) or a finding's evidence; null for none.</summary>
    private string? SummaryOf(CauseRow? row) =>
        row is not null && CauseCopy(row.Key) is { } copy ? copy.Summary?.Invoke() ?? copy.Evidence : null;

    /// <summary>
    /// The window's sentence for a tag the stats count, as its row's columns say it: "Last 6 hours: it grew 4.9 GB,
    /// PoolWatch's own cache clears freed 4.8 GB of it, and it is 103 MB higher. Without the clears it would grow 836.3
    /// MB/h."; null for any other row.
    /// </summary>
    private string? WindowSentence(PoolTag? tag) =>
        tag is { } t && _causesWindow is { } w && w.Stats.Tags.TryGetValue(t, out var c) ? GrowthText.TagSentence(w.Picked, w.Stats, c) : null;

    /// <summary>The known issues matched with the Simple view's cards (SetupContext), and when: read at most once a minute, only for a selected row.</summary>
    private (long Ms, IReadOnlyList<Recommendation> Cards, IReadOnlyList<KnownIssueMatch> Matches)? _knownIssues;

    /// <summary>The notes of the known issues about <paramref name="tag"/> (what PoolWatch saw, what helps, who found it), or "".</summary>
    private string KnownIssueNotes(PoolTag tag)
    {
        long nowMs = Core.Model.Moment.Now().Ms; // at most once a minute, on the clock that only goes forward
        if (_knownIssues is not { } known || nowMs - known.Ms >= (long)SimpleEvery.TotalMilliseconds)
        {
            var (cards, matches) = _context.SuggestionsAndKnownIssues();
            _knownIssues = known = (nowMs, cards, matches);
        }
        return string.Join("\r\n\r\n", known.Matches.Where(m => m.Tags.Contains(tag)).Select(m => m.Note(known.Cards)));
    }

    private readonly Dictionary<string, (DateTime written, string text)> _reportText = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Json, string Text)> _liveText = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What the details of an open incident say about its folder: the details are live, the folder is written within the
    /// disk budget (so it can be behind them), when it was last written, what its events.csv holds while it is open (a
    /// re-opened one's too: the first events from where its window started when the file was begun, which follow the
    /// window's start as the growth's start is measured again, the file starting again from them until its last row says to when it holds them;
    /// the first PoolWatch still held, where it had already let go of events from there), and that Export report writes
    /// it whole first, with both ends of events.csv from memory.
    /// </summary>
    internal static string LiveFolderNote(DateTime? writtenUtc) =>
        "These details are live, from AI Dev Companion's memory. While the incident is open AI Dev Companion writes its report folder within its disk " +
        "budget, so on a busy PC the folder can be behind them" + (writtenUtc is { } w ? $" (its report was last written at {Fmt.Stamp(w)})" : " (its report is being written)") +
        ": report.md and report.json at each refresh the budget has room for, the timeline chart and the CSV files when it has room to spare, " +
        "and all of it when the incident closes. Until then events.csv holds up to the first 500 events from where the incident's window started " +
        "when the file was begun (fewer while the budget holds rows back; the first AI Dev Companion still held, when it had already let go of events from " +
        "there, which the file then says; a re-opened incident's holds both ends as its last close wrote them). AI Dev Companion " +
        "measures the growth's start again as it goes on, and the first events follow the window's start, at most every 10 minutes: a file that " +
        "is still being filled starts again from the new start, one whose last row says to when it holds its events stays as written until the incident closes, and report.md " +
        "says where the file's rows are from and where the window starts now whenever the two differ. When the incident closes with more events " +
        "than those first 500, AI Dev Companion replaces the file with both ends of the window as it is measured then: the first events and the latest up to the " +
        "window's end, up to 500 of each, and a row between them saying how many events were left " +
        "out, if any were. Export report writes the folder whole first. Its zip has both ends of events.csv, from memory, with a report.md that counts them.";

    /// <summary>
    /// The incident's report summary as the details show it (<see cref="UiActions.IncidentDetails"/>: no Markdown marks, the
    /// kind and confidence in words, local times). An open incident's comes from memory (<see cref="UiData.Live"/>), so it is
    /// never behind its folder, with when the folder was last written; any other's from report.json, re-read when the report
    /// is rewritten. Copy summary copies it as report.json has it, but for the confidence (<see cref="UiActions.IncidentSummaryNow"/>).
    /// </summary>
    private string IncidentDetails(CauseRow row)
    {
        if (row.Folder is not { } dir) return "";
        if (UiData.Live(_analysis, dir) is { } live)
        {
            if (_liveText.TryGetValue(dir, out var shown) && ReferenceEquals(shown.Json, live.Json)) return shown.Text;
            string text = CopyText.IncidentDetails(live.Json).TrimEnd() + "\r\n\r\n" + LiveFolderNote(live.WrittenUtc);
            _liveText[dir] = (live.Json, text);
            return text;
        }
        _liveText.Remove(dir);
        string json = Path.Combine(dir, "report.json");
        try
        {
            var info = new FileInfo(json);
            if (!info.Exists) return "The report is being written.";
            if (_reportText.TryGetValue(dir, out var c) && c.written == info.LastWriteTimeUtc) return c.text;
            string text = info.Length > 16 << 20 ? "The report is too large to show here: open the report folder."
                : UiActions.IncidentDetails(dir).TrimEnd() + "\r\n\r\nThe full report (report.md, with the timeline chart, every suspect's evidence and a draft bug report) is in the report folder.";
            _reportText[dir] = (info.LastWriteTimeUtc, text);
            return text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return "The report could not be read just now (" + ex.Message + ").";
        }
    }

    /// <summary>A growing tag: the plain answer, the top suspects with their evidence, and the recent notable events.</summary>
    private string TagDetails(CauseRow row)
    {
        if (row.Tag is not { } tag) return "";
        var sb = new System.Text.StringBuilder();
        // For the expert: the tag code, its driver and its technical description (the row shows the everyday name).
        var info = _analysis.Knowledge.Lookup(tag);
        string driver = PlainWords.Driver(info.Owner);
        sb.Append($"Pool tag {tag.ToDisplay()}{(driver.Length > 0 ? $", allocated by {driver}" : "")}{(info.Description.Length > 0 ? $": {info.Description}" : "")}.\r\n\r\n");
        if (WindowSentence(tag) is { } said) sb.Append(said).Append("\r\n\r\n");
        if (row.Active is false) return sb.Append("Released: whatever exited or was deleted then was holding this memory.").ToString();
        // The ranking is built in the background (PumpRankings); this text is replaced when it arrives.
        if (_rankings.Get(tag) is not { } v)
            return sb.Append(_rankings.Tried(tag) && !_rankings.Building(tag) ? "Not enough samples yet to rank the suspects." : "Ranking the suspects…").ToString();
        sb.Append(v.Answer.Line).Append("\r\n");
        sb.Append(v.TraceBacked ? "The confirmation trace's owners come first; the rest are correlation only.\r\n" : "Suspects are ranked by correlation, not proof.\r\n");
        int n = 0;
        foreach (var o in v.Owners.Where(o => o.Meaningful).Take(3)) sb.Append(TagDetailsOwner(++n, o));
        if (n == 0) sb.Append("\r\nNo suspect stood out.\r\n");
        var events = v.Events.Where(e => e.Notable).TakeLast(10).ToList();
        if (events.Count > 0)
        {
            sb.Append("\r\nRecent events:\r\n");
            foreach (var e in events) sb.Append("   ").Append(e.Text).Append("\r\n");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Suspect <paramref name="n"/> in a growing tag's details: its name and its confidence in the words of the Confidence
    /// column ("2. Codex: strong evidence (correlation only)"), its evidence, its processes and a command line.
    /// </summary>
    internal static string TagDetailsOwner(int n, OwnerSuspect o)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"\r\n{n}. {o.Name}: {PlainWords.Confidence(o.Confidence)}{(o.CorrelationOnly ? " (correlation only)" : "")}\r\n");
        foreach (var p in o.Plain) sb.Append("   - ").Append(p).Append("\r\n");
        if (o.Members.Count > 0) sb.Append("   ").Append(ProcessesLine(o)).Append("\r\n");
        if (o.Members.FirstOrDefault(m => m.CommandLine is not null)?.CommandLine is { } cl) sb.Append("   Command line: ").Append(cl).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>An owner's first five processes, then how many more it has: all of them, not only the ones the row kept.</summary>
    internal static string ProcessesLine(OwnerSuspect o) =>
        "Processes: " + string.Join("; ", o.Members.Take(5).Select(m => PlainWords.WithPid(m.DisplayName, m.Key.Pid)))
        + (o.MemberCount > 5 ? $" and {o.MemberCount - 5} more" : "");

    private string ProcessDetails(CauseRow row)
    {
        if (row.Candidate is not { } p) return "";
        var rec = _engine.Registry.Get(p.Key);
        var sb = new System.Text.StringBuilder();
        sb.Append($"{p.Name}, PID {p.Key.Pid}{(p.StartUtc > DateTime.MinValue ? $", started {Fmt.Stamp(p.StartUtc)}" : "")}.\r\n");
        string over = p.Over > TimeSpan.Zero ? $" (over {Fmt.Duration(p.Over)})" : "";
        sb.Append($"Handles: {p.Handles:N0}, was {p.HandlesBefore:N0}{over}.\r\n");
        sb.Append($"Pool charged to it: {Fmt.Bytes(p.Quota)}, was {Fmt.Bytes(p.QuotaBefore)}{over}.\r\n");
        sb.Append($"I/O: {p.OpsPerSec:N0} operations a second.\r\n");
        if (rec is not null)
        {
            if (rec.OrphanedUtc is { } o) sb.Append($"Kept running after its parent exited (at {Fmt.Clock(o)}).\r\n");
            var chain = _engine.Registry.Ancestry(rec.Key);
            if (chain.Count > 1) sb.Append("Started by: ").Append(string.Join(" › ", chain.Select(r => r.DisplayName))).Append("\r\n");
            if (rec.CommandLine is { } cl) sb.Append("Command line: ").Append(cl).Append("\r\n");
            if (rec.ImagePath is { } path) sb.Append("Path: ").Append(path).Append("\r\n");
        }
        sb.Append("\r\nA process whose handles or pool charge keep rising holds kernel pool; if it is not meant to, closing it gives the memory back.");
        return sb.ToString();
    }

    private static string FindingDetails(CauseRow row)
    {
        if (row.Finding is not { } f) return "";
        var sb = new System.Text.StringBuilder();
        sb.Append(f.Title).Append("\r\n");
        foreach (var d in f.Details) sb.Append(d).Append("\r\n");
        if (f.Data.GetValueOrDefault("commandLine") is string cl) sb.Append("\r\nCommand line: ").Append(cl).Append("\r\n");
        sb.Append($"\r\n{Fmt.Stamp(f.TimeUtc)} ({f.Kind}, {f.Severity.ToString().ToLowerInvariant()})");
        return sb.ToString();
    }

    /// <summary>What the right-click menu can copy for a Pool causes row.</summary>
    private CopyInfo? CauseCopy(object? key)
    {
        if (key is not string k || _causeByKey.GetValueOrDefault(k) is not { } row) return null;
        switch (row.Kind)
        {
            case CauseKind.Incident when row.Folder is { } dir:
                return new CopyInfo(null, null, dir, null, () => _actions.IncidentSummaryNow(dir));
            case CauseKind.Tag when row.Tag is { } tag && _rankings.Get(tag) is { } ranked: // none after the window hid: nothing to copy
                return new CopyInfo(null, null, null, null, () => TagSummary(ranked));
            case CauseKind.Process when row.Process is { } pk && _engine.Registry.Get(pk) is { } r:
                return new CopyInfo(r.Pid.ToString(), r.CommandLine, r.ImagePath, null, null);
            case CauseKind.Finding when row.Finding is { } f:
                return new CopyInfo(f.Pid != 0 ? f.Pid.ToString() : null, f.Data.GetValueOrDefault("commandLine") as string, f.ReportDir,
                    string.Join("\r\n", new[] { f.Title }.Concat(f.Details)), null);
            default:
                return null;
        }
    }

    internal static string OwnerDetails(OwnerSuspect o, TagViewData v)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"{o.Name}: {PlainWords.Confidence(o.Confidence)}{(o.CorrelationOnly ? " (correlation only: the confirmation trace did not see it allocate this tag)" : "")} ({o.Owner.Kind})");
        foreach (var p in o.Plain) sb.AppendLine("• " + p);
        sb.AppendLine();
        // What the trace saw this owner's processes do, each with its identity, chain and command line.
        if (o.Trace is { } t)
        {
            sb.AppendLine($"Traced processes ({t.Processes.Count}, net {Fmt.Bytes(t.Net)}, {t.Allocs:N0} allocations, {t.Frees:N0} frees):");
            foreach (var p in t.Processes.OrderByDescending(p => p.Usage.NetBytes).Take(20))
            {
                sb.AppendLine($"{p.Name}  (PID {p.Usage.Pid}{(p.StartUtc is { } st ? $", started {Fmt.Clock(st)}" : "")}{(p.ExitUtc is { } ex ? $", exited {Fmt.Clock(ex)}" : "")}): {Fmt.SignedBytes(p.Usage.NetBytes)} net");
                if (p.Chain.Count > 1) sb.AppendLine("   chain: " + string.Join(" › ", p.Chain));
                if (p.CommandLine is { } tcl) sb.AppendLine("   command line: " + tcl);
            }
            if (t.Processes.Count > 20) sb.AppendLine($"… and {t.Processes.Count - 20} more traced processes");
            if (o.Members.Count > 0) sb.AppendLine().AppendLine("Seen by correlation:");
        }
        for (int i = 0; i < o.Members.Count && i < 20; i++)
        {
            var m = o.Members[i];
            var id = o.Identities[i];
            sb.AppendLine($"{id.Display}  (PID {m.Key.Pid}, started {Fmt.Clock(m.StartUtc)}{(m.ExitUtc is { } x ? $", exited {Fmt.Clock(x)}" : "")}{(m.IsOrphan ? ", kept running after its parent exited" : "")})");
            if (m.Ancestry.Count > 1) sb.AppendLine("   chain: " + string.Join(" › ", m.Ancestry));
            if (m.CommandLine is { } cl) sb.AppendLine("   command line: " + cl);
            if (m.ImagePath is { } path) sb.AppendLine("   path: " + path);
            foreach (var e in m.Evidence) sb.AppendLine("   raw: " + e);
        }
        if (o.MemberCount > 20) sb.AppendLine($"… and {o.MemberCount - 20} more processes");
        return sb.ToString().TrimEnd(); // AppendLine is \r\n on Windows: a TextBox needs that
    }

    /// <summary>A tag's answer, window and suspects with their evidence, as plain text (Copy summary on a tag row).</summary>
    internal static string TagSummary(TagViewData v)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(v.Answer.Line).Append("\r\n");
        sb.Append($"{v.Title}\r\nWindow: {Fmt.Stamp(v.FromUtc)} to {Fmt.Stamp(v.ToUtc)}, growth from {Fmt.Clock(v.OnsetUtc)}\r\n\r\n");
        int n = 0;
        foreach (var o in v.Owners.Where(o => o.Meaningful).Take(5)) sb.Append($"{++n}. ").Append(OwnerDetails(o, v)).Append("\r\n\r\n");
        if (n == 0) sb.Append("No suspect stood out.\r\n");
        return sb.ToString().TrimEnd() + "\r\n";
    }

    // ---------------------------------------------------------------- refresh

    /// <summary>The last window read, by sample and span: the panel and Pool causes read the same one once per new sample.</summary>
    private (long Samples, TimeSpan Span, GrowthWindow Stats)? _growthRead;

    private GrowthWindow GrowthOf(TimeSpan span)
    {
        long samples = _engine.SampleCount;
        if (_growthRead is { } read && read.Samples == samples && read.Span == span) return read.Stats;
        var stats = UiData.Growth(_analysis, span);
        _growthRead = (samples, span, stats);
        return stats;
    }

    private void UpdateTimer()
    {
        bool active = Visible && WindowState != FormWindowState.Minimized;
        if (_timer.Enabled == active) return;
        _timer.Enabled = active;
        if (active) RefreshNow();
    }

    private long _statusSamples = -1;
    private bool _graphVisible;

    public void RefreshNow() => RefreshNow(force: false);

    private void RefreshNow(bool force)
    {
        if (!Visible || WindowState == FormWindowState.Minimized) return;
        SafeRefresh(() => RefreshVisible(force));
    }

    private void RefreshVisible(bool force)
    {
        using var _ui = Core.Util.Profiler.Stage("ui.refresh");
        bool graphVisible = Current.ShowsGraph;
        if (graphVisible != _graphVisible)
        {
            _graphVisible = graphVisible;
            if (graphVisible)
            {
                _statusSamples = -1;
            }
            else
            {
                _chart.Release();
                _growthRead = null;
            }
        }
        if (_engine.SampleCount != _statusSamples || force) // the chart and the header change only with a new sample
        {
            _statusSamples = _engine.SampleCount;
            if (graphVisible)
            {
                _chart.StartedUtc = UiData.StartedUtc(_analysis);
                _chart.SetData(UiData.Chart(_analysis, _chart.Span));
                _chart.SetClears(UiData.Clears(_analysis, _chart.Span));
                if (IsAdvanced)
                {
                    _growth.Show(_window, GrowthOf(_window.Span));
                    if (_chart.ShowRam)
                    {
                        var (columns, total) = UiData.Ram(_analysis, _chart.Span);
                        _chart.SetRam(columns, total);
                    }
                }
                var state = UiData.State(_analysis);
                UpdateHeader(state);
            }
        }
        if (Current.Area == SuiteArea.Overview)
            RefreshOverview();
        else if (graphVisible && !IsAdvanced)
            using (Core.Util.Profiler.Stage(RefreshStage(advanced: false, 0))) ReadSimple(force);
        else if (Current.ShowsDetails)
            using (Core.Util.Profiler.Stage(RefreshStage(advanced: true, Current.PageIndex)))
                switch (Current.PageIndex)
                {
                    case 0: RefreshCauses(force); break;
                    case 1: _servicesTab.Refresh(); break;
                    case 2: _tasksTab.Refresh(); break;
                }
        ShowUpdate(_update());
        RefreshChangeCount();
        if (graphVisible) PumpRankings();
    }

    private void RefreshOverview()
    {
        var status = _context.Shell.ReadStorageOverview();
        if (!status.IsCompleted && status != _pendingStatus)
            _ = RefreshWhenReady(status);
        _overview.Display(OverviewReader.Read(_context, _overviewChanges, IsAdvanced),
            status.IsCompletedSuccessfully ? status.Result : StorageOverviewText.Loading);
    }

    private async Task RefreshWhenReady(Task<StorageOverviewText> status)
    {
        _pendingStatus = status;
        await status;
        if (_pendingStatus != status || IsDisposed || Disposing) return;
        _pendingStatus = null;
        if (Current.Area == SuiteArea.Overview && Visible && WindowState != FormWindowState.Minimized)
            SafeRefresh(RefreshOverview);
    }

    /// <summary>
    /// The profiled stage of a refresh of the view on screen: ui.simple for the Simple view, ui.page&lt;tab&gt; for the
    /// Advanced view's selected tab (0 Pool causes, 1 Services, 2 Tasks and startup apps). Only the view on screen is read.
    /// </summary>
    internal static string RefreshStage(bool advanced, int tab) => advanced ? "ui.page" + tab : "ui.simple";

    /// <summary>
    /// The count beside Active changes: the changes in effect, read off the UI thread when <see cref="ChangeCountSchedule"/>
    /// says it is due, and shown back on the UI thread.
    /// </summary>
    internal void ChangesMade()
    {
        if (IsDisposed || Disposing) return;
        _countSchedule.Soon();
        _overviewChanges = null;
        _changesCount.Count = null;
        if (!Visible || WindowState == FormWindowState.Minimized) return;
        if (Current.Area == SuiteArea.Overview) SafeRefresh(RefreshOverview);
        RefreshChangeCount();
    }

    private void RefreshChangeCount()
    {
        if (!_countSchedule.Start(Core.Model.Moment.Now())) return;
        var ledger = _context.Ledger;
        Task.Run(() => OverviewChanges.From(ledger.List())).ContinueWith(t =>
        {
            void ShowCount()
            {
                bool current = _countSchedule.Done();
                if (t.IsFaulted) _engine.Log.Info("the active changes were not counted: " + t.Exception!.GetBaseException().Message);
                if (!current)
                {
                    if (!IsDisposed && Visible && WindowState != FormWindowState.Minimized) RefreshChangeCount();
                    return;
                }
                _overviewChanges = t.IsCompletedSuccessfully ? t.Result : OverviewChanges.Unavailable;
                _changesCount.Count = _overviewChanges.BadgeCount;
                if (Current.Area == SuiteArea.Overview && Visible && WindowState != FormWindowState.Minimized)
                    SafeRefresh(RefreshOverview);
            }
            try
            {
                if (!IsDisposed && IsHandleCreated) BeginInvoke(ShowCount);
                else _countSchedule.Done();
            }
            catch (InvalidOperationException) { _countSchedule.Done(); } // the window is closing
        }, TaskScheduler.Default);
    }

    /// <summary>The count beside Active changes as shown, or null before it was read (CI, tests).</summary>
    internal int? ActiveChangesCount => _changesCount.Count;

    /// <summary>The update notice at the bottom of the window, set only when the release to tell about changed.</summary>
    internal void ShowUpdate(UpdateRelease? release)
    {
        if (release == _shownUpdate) return;
        _shownUpdate = release;
        _updateNotice.Visible = release is not null;
        if (release is null) return;
        const string link = "See what's new";
        _updateNotice.Text = $"{release.Text}. {link}";
        _updateNotice.LinkArea = new LinkArea(_updateNotice.Text.Length - link.Length, link.Length);
        FitUpdateNotice();
    }

    private void FitUpdateNotice()
    {
        if (_shownUpdate is null) return;
        int width = _footer.ClientSize.Width - _footer.Padding.Horizontal - _updateNotice.Margin.Horizontal;
        foreach (Control item in _footer.Controls)
        {
            if (item != _updateNotice && (item != _changesCount || _changesCount.Count is not null))
                width -= item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
        }
        var maximum = new Size(Math.Max(1, width), 0);
        if (_updateNotice.MaximumSize != maximum) _updateNotice.MaximumSize = maximum;
    }

    /// <summary>The update notice as shown, or null (CI).</summary>
    internal string? UpdateNotice => _updateNotice.Visible ? _updateNotice.Text : null;

    private PoolTag? _leadTag;
    private List<PoolTag> _rankTags = [];

    /// <summary>
    /// Starts the next tag ranking in the background (TagRankings / RankPlan): the status line's lead tag first, then, in the
    /// Advanced view, the list's tag rows and the selected row's tag at once. When it is done the rows and the status line
    /// are refreshed.
    /// </summary>
    private void PumpRankings()
    {
        var wanted = new List<PoolTag>();
        if (_leadTag is { } lead) wanted.Add(lead);
        if (IsAdvanced) wanted.AddRange(_rankTags.Where(t => t != _leadTag));
        PoolTag? selected = IsAdvanced && SelectedRow() is { Kind: CauseKind.Tag, Active: true, Tag: { } sel } ? sel : null;
        _rankings.Pump(tag => TagViewBuilder.Build(_analysis, _engine.Registry, tag), wanted, selected, () =>
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(OnRanked); }
            catch (InvalidOperationException) { } // the window is closing
        });
    }

    private void OnRanked()
    {
        _causesSamples = -1; // rebuild the rows (the new cause) and the status line (the lead's cause) on this refresh
        _statusSamples = -1;
        RefreshNow();
    }

    /// <summary>The item (row key) each read-only text box shows, so a refresh knows a new item from an update of the same one.</summary>
    private readonly Dictionary<TextBox, object?> _textItems = new();

    /// <summary>
    /// Updates a read-only text box without making it jump. A different <paramref name="item"/> always replaces the
    /// text, even while text is selected. For the same item the first visible line and the caret are kept, and a selection
    /// is kept when the selected text is unchanged; an update that would destroy the selection waits only while the box
    /// has focus (Core.Util.TextRefresh).
    /// </summary>
    private void SetText(TextBox tb, string text, object? item)
    {
        bool same = _textItems.TryGetValue(tb, out var shown) && Equals(shown, item);
        var action = TextRefresh.Plan(tb.Text, text, same, tb.SelectionStart, tb.SelectionLength, tb.ContainsFocus);
        if (action == TextRefreshAction.Hold) return;
        _textItems[tb] = item;
        if (action == TextRefreshAction.None) return;
        if (action == TextRefreshAction.Replace)
        {
            tb.Text = text; // a new item starts at the top with nothing selected
            tb.Select(0, 0);
            return;
        }
        int selStart = tb.SelectionStart, selLen = tb.SelectionLength;
        int firstLine = tb.IsHandleCreated ? (int)SendMessage(tb.Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero) : 0;
        tb.Text = text;
        if (action == TextRefreshAction.UpdateKeepSelection) tb.Select(selStart, selLen);
        else tb.Select(Math.Min(selStart, text.Length), 0);
        // EM_SETSEL does not scroll; put the same line back at the top (setting the text scrolled to line 0).
        if (firstLine > 0 && tb.IsHandleCreated) SendMessage(tb.Handle, EM_LINESCROLL, IntPtr.Zero, (IntPtr)firstLine);
    }

    private const int EM_GETFIRSTVISIBLELINE = 0x00CE, EM_LINESCROLL = 0x00B6;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private string? _lastRefreshError;

    /// <summary>
    /// A refresh runs from the timer and from selection events, outside <see cref="UiActions.Guarded"/>; an exception
    /// there went to WinForms' unhandled-exception path. It is logged (once per distinct error) and the window keeps running.
    /// </summary>
    private void SafeRefresh(Action refresh)
    {
        try { refresh(); }
        catch (Exception ex)
        {
            string sig = ex.GetType().Name + ": " + ex.Message;
            if (sig == _lastRefreshError) return;
            _lastRefreshError = sig;
            try { _engine.Log.Info("window refresh failed (the window keeps running): " + ex); } catch { }
        }
    }

    /// <summary>Ctrl+C in a read-only text box goes through the copy redaction setting too.</summary>
    private void EnableTextCopy(TextBox tb) => tb.KeyDown += (_, e) =>
    {
        if (e.Control && e.KeyCode == Keys.C && tb.SelectionLength > 0) { _actions.Copy(tb.SelectedText); e.Handled = e.SuppressKeyPress = true; }
    };

    /// <summary>What the right-click menu can copy for a row (null entries are left out of the menu).</summary>
    private sealed record CopyInfo(string? Pid, string? CommandLine, string? Path, string? Evidence, Func<string>? Summary);

    private void EnableCopy(ListView lv, Func<object?, CopyInfo?> info)
    {
        lv.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.C) { _actions.Copy(RowsText(lv, selectedOnly: true)); e.Handled = true; }
        };
        var menu = new ContextMenuStrip();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            var key = lv.SelectedItems.Count > 0 ? lv.SelectedItems[0].Tag : null;
            if (key is null) { e.Cancel = true; return; }
            menu.Items.Add("Copy row", null, (_, _) => _actions.Copy(RowsText(lv, selectedOnly: true)));
            menu.Items.Add("Copy all rows", null, (_, _) => _actions.Copy(RowsText(lv, selectedOnly: false)));
            if (info(key) is { } i)
            {
                if (i.CommandLine is { } cl) menu.Items.Add("Copy command line", null, (_, _) => _actions.Copy(cl));
                if (i.Path is { } p) menu.Items.Add("Copy path", null, (_, _) => _actions.Copy(p));
                if (i.Pid is { } pid) menu.Items.Add("Copy PID", null, (_, _) => _actions.Copy(pid));
                if (i.Evidence is { } ev) menu.Items.Add("Copy evidence", null, (_, _) => _actions.Copy(ev));
                if (i.Summary is { } sum) menu.Items.Add("Copy summary", null, (_, _) => _actions.Guarded(this, "Copy summary", () => _actions.Copy(sum())));
            }
        };
        lv.ContextMenuStrip = menu;
    }

    /// <summary>Tab-separated text with a header row: exactly the cells the list shows.</summary>
    internal static string RowsText(ListView lv, bool selectedOnly)
    {
        var headers = lv.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToList();
        var items = selectedOnly ? lv.SelectedItems.Cast<ListViewItem>() : lv.Items.Cast<ListViewItem>();
        return CopyText.Tsv(headers, items.OrderBy(i => i.Index).Select(i => (IReadOnlyList<string>)Enumerable.Range(0, headers.Count)
            .Select(c => c < i.SubItems.Count ? i.SubItems[c].Text : "").ToList()));
    }

    private readonly Dictionary<ListView, ListSync> _syncs = new();
    private readonly Dictionary<ListView, string> _listSignature = new();

    /// <summary>
    /// Updates a list in place (no clear-and-rebuild: that made the window flash). Rows are matched by their Tag; the
    /// selection and scroll position stay, and the order is held while a row is selected or the mouse is over the list.
    /// </summary>
    /// <returns>False when the rows were unchanged (nothing was touched).</returns>
    /// <param name="forceOrder">The owner sorted the list: its new order applies at once, also with a row selected.</param>
    private bool Update(ListView lv, List<ListViewItem> items, bool forceOrder = false)
    {
        // Unchanged rows: nothing to do (even an in-place sync walks every row).
        var sig = new System.Text.StringBuilder(items.Count * 64);
        foreach (var it in items)
        {
            sig.Append(it.Tag).Append('\u001e');
            foreach (ListViewItem.ListViewSubItem sub in it.SubItems) sig.Append(sub.Text).Append('\u001f');
            sig.Append(it.BackColor.ToArgb()).Append(it.ForeColor.ToArgb()).Append('\n');
        }
        string signature = sig.ToString();
        if (!_syncs.TryGetValue(lv, out var sync)) _syncs[lv] = sync = new ListSync(lv);
        if (!sync.OrderHeld && !forceOrder && _listSignature.TryGetValue(lv, out var last) && last == signature) return false;
        _listSignature[lv] = signature;
        _repopulating = true;
        try
        {
            sync.Update(items.Select(i => new ListSync.Row(i.Tag!, i.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text).ToArray(),
                i.BackColor == Color.Empty || i.BackColor == SystemColors.Window ? null : i.BackColor,
                Fore: i.ForeColor == Color.Empty || i.ForeColor == SystemColors.WindowText ? null : i.ForeColor)).ToList(), forceOrder);
        }
        catch (Exception) { /* the handle may not exist yet (hidden tab) */ }
        finally { _repopulating = false; }
        return true;
    }

    /// <summary>
    /// The elevated app's redaction for exports and copies: the home folder in its long and 8.3 forms (TEMP is often
    /// C:\Users\JOHNDO~1\AppData\Local\Temp) and the TEMP folders, so a short path in a command line cannot carry part of
    /// the user name out of a redacted export. TEMP is redacted as &lt;TEMP&gt;: PoolWatch's own (the launcher sets it to
    /// the profile's) and the account's, which its other programs use (a TEMP the user moved included).
    /// </summary>
    internal static RedactionInfo CurrentRedaction() => CurrentRedaction(Engine.UserEnvironment.Read());

    internal static RedactionInfo CurrentRedaction(IReadOnlyDictionary<string, string> account)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var homes = new List<string> { home };
        if (ShortPath(home) is { } sh && !sh.Equals(home, StringComparison.OrdinalIgnoreCase)) homes.Add(sh);
        var temps = new List<string>();
        foreach (var v in new[] { "TEMP", "TMP" })
            foreach (var t in new[] { Environment.GetEnvironmentVariable(v), account.GetValueOrDefault(v) })
                if (t is { Length: > 3 } && !temps.Contains(t, StringComparer.OrdinalIgnoreCase))
                {
                    temps.Add(t);
                    if (ShortPath(t) is { } st) temps.Add(st);
                }
        return new(Environment.UserName, Environment.MachineName, homes.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), Environment.UserDomainName,
            System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value, temps.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static string? ShortPath(string path)
    {
        var sb = new System.Text.StringBuilder(520);
        try { return GetShortPathName(path, sb, sb.Capacity) is > 0 and < 520 ? sb.ToString() : null; } catch { return null; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint GetShortPathName(string longPath, System.Text.StringBuilder shortPath, int size);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing the window hides it; the tray keeps monitoring. Exit is in the tray menu.
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    // ---------------------------------------------------------------- CI

    /// <summary>The CI soak's walk and its minute timer (<see cref="StartSoakCycle"/>); null otherwise.</summary>
    private SoakWalk? _soakWalk;
    private System.Windows.Forms.Timer? _soakTimer;

    /// <summary>
    /// CI soak: every minute show the next page, as a user would: the Simple view, then Pool causes with its top row
    /// selected, then Services, then Tasks and startup apps (profiled as ui.simple, ui.page0, ui.page1 and ui.page2;
    /// <see cref="SoakWalk"/>).
    /// </summary>
    public void StartSoakCycle()
    {
        var walk = _soakWalk = new SoakWalk(_detailsPages.Length);
        var t = _soakTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        t.Tick += (_, _) => SafeRefresh(() =>
        {
            if (walk.Next() is not { } page) return; // stopped for the end-of-run screenshots
            if (page < 0) { _switch.ShowMemory(false); return; }
            _switch.ShowAdvanced(page); // as a suggestion opens a tab: from the Simple view only that tab is read
            if (page == 0 && _causes.Items.Count > 0 && _causes.SelectedItems.Count == 0) _causes.Items[0].Selected = true;
            RefreshNow();
        });
        t.Start();
    }

    /// <summary>
    /// CI soak: the walk stops before the end-of-run screenshots and checks, so its last step (due with them) cannot put
    /// the window on another view under a shot.
    /// </summary>
    public void StopSoakCycle()
    {
        _soakWalk?.Stop();
        _soakTimer?.Stop();
    }

    /// <summary>The selected tab's row count (CI).</summary>
    private static int Rows(ListView lv) => lv.Items.Count;

    /// <summary>The header buttons the window shows now (CI: what is on screen, not what the view should show).</summary>
    private List<string> VisibleButtons() => _headerButtons.Where(b => b.Visible).Select(b => b.Text).ToList();

    /// <summary>
    /// CI: the Simple view as the window opens (its buttons, footer, line, cards and anything clipped or overlapping), then
    /// the Advanced view (status, rows, the selected row's details, whether a refresh keeps rows and the selection, whether
    /// anything is clipped or overlaps at the window's size and at its smallest), Settings with its Advanced grid, whether
    /// hiding the window stops the refresh timer, and whether Pool causes lists its rows again once the window shows after a
    /// hide.
    /// </summary>
    public object SmokeStats()
    {
        _switch.ShowMemory(false);
        Application.DoEvents();
        var simple = new
        {
            buttons = VisibleButtons(),
            footer = new[] { _activeChanges.Text, _advancedBox.Text },
            watches = VisibleWatches(),
            activeChanges = _changesCount.Count,
            tabsShown = _pages.Visible,
            view = _simple.SmokeStats(_headerView.Facts.NextTitle),
            layoutProblems = LayoutProblems(),
        };
        SetView(true);
        Application.DoEvents();
        var advancedButtons = VisibleButtons();
        var advancedWatches = VisibleWatches();
        _switch.ShowAdvanced(1);
        RefreshNow(force: true);
        int serviceRows = _servicesTab.Rows;
        _switch.ShowAdvanced(0);
        RefreshNow(force: true);
        var kinds = _causeRows.GroupBy(r => r.Kind.ToString()).ToDictionary(g => g.Key, g => g.Count());
        // No flashing: one refresh keeps the row objects and the selection; Ctrl+C copies exactly what the row shows.
        var before = _causes.Items.Cast<ListViewItem>().ToDictionary(i => i.Tag!, i => i);
        _causes.SelectedItems.Clear();
        if (_causes.Items.Count > 0) _causes.Items[0].Selected = true;
        ShowCauseDetails();
        var selectedKey = _causes.SelectedItems.Count > 0 ? _causes.SelectedItems[0].Tag : null;
        RefreshNow(force: true);
        int kept = _causes.Items.Cast<ListViewItem>().Count(i => before.TryGetValue(i.Tag!, out var old) && ReferenceEquals(old, i));
        double identityKept = _causes.Items.Count == 0 ? 0 : kept / (double)_causes.Items.Count;
        bool selectionKept = selectedKey is not null && _causes.SelectedItems.Count == 1 && Equals(_causes.SelectedItems[0].Tag, selectedKey);
        string copied = RowsText(_causes, selectedOnly: true);
        var lines = copied.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        bool copyMatches = lines.Length == 2 && lines[0] == string.Join('\t', _causes.Columns.Cast<ColumnHeader>().Select(c => c.Text)) &&
                           _causes.SelectedItems.Count == 1 && lines[1] == string.Join('\t', _causes.SelectedItems[0].SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => CopyText.Cell(s.Text)));
        string detailsTitle = _detailTitle.Text, details = _detailText.Text;
        // Every tab, each with the tab selected (a hidden page is not laid out for the user): Services and Tasks and startup
        // apps once their lists have loaded, as the user sees them (their wrapping bars are what clipped before).
        _switch.ShowAdvanced(1);
        RefreshNow(force: true);
        for (int i = 0; i < 200 && !_servicesTab.Loaded; i++) { Application.DoEvents(); Thread.Sleep(100); }
        _switch.ShowAdvanced(2);
        RefreshNow(force: true);
        for (int i = 0; i < 200 && !_tasksTab.Loaded; i++) { Application.DoEvents(); Thread.Sleep(100); }
        List<string> BothTabs()
        {
            _switch.ShowAdvanced(0);
            Application.DoEvents();
            var p = LayoutProblems().Select(x => "Pool causes: " + x).ToList();
            _switch.ShowAdvanced(1);
            Application.DoEvents();
            p.AddRange(LayoutProblems().Select(x => "Services: " + x));
            _switch.ShowAdvanced(2);
            Application.DoEvents();
            p.AddRange(LayoutProblems().Select(x => "Tasks and startup apps: " + x));
            _switch.ShowAdvanced(0);
            return p;
        }
        var layout = BothTabs();
        // The smallest size the window allows: the CI asserts it clean too.
        var size = Size;
        Size = MinimumSize;
        Application.DoEvents();
        var layoutAtMinimum = BothTabs();
        Size = size;
        Application.DoEvents();
        // The Settings form and its Advanced grid, each shown as it opens.
        var settingsLayout = new List<string>();
        var settingsForm = new List<string>();
        using (var settings = _context.NewSettings())
        {
            settings.Show(this);
            Application.DoEvents();
            ClippedControls(settings, settingsLayout);
            // The form sizes itself to its content: it must still fit the screen it opens on.
            if (Screen.FromControl(settings).WorkingArea is var area && (settings.Height > area.Height || settings.Width > area.Width))
                settingsLayout.Add($"the Settings form ({settings.Size}) is larger than the screen's working area ({area.Size})");
            // Every text on the form, its grey hints too (CI checks the token-leak guard's line is there), its choices and the
            // value its select shows (the cleanup's days).
            void Texts(Control parent) { foreach (Control c in parent.Controls) { if (c is ButtonBase or Label or ComboBox) settingsForm.Add(c.Text); Texts(c); } }
            Texts(settings);
            settings.Hide();
            var advanced = settings.Advanced;
            advanced.Show(this);
            Application.DoEvents();
            var advancedLayout = new List<string>();
            ClippedControls(advanced, advancedLayout);
            settingsLayout.AddRange(advancedLayout.Select(x => "Advanced: " + x));
            advanced.Hide();
        }
        // Read before hiding: the window drops its rows when it hides.
        var rows = new Dictionary<string, int>
        {
            ["Pool causes"] = _causeRows.Count, ["Services"] = Math.Max(serviceRows, _servicesTab.Rows), ["Tasks and startup apps"] = _tasksTab.Rows.Count,
        };
        var likelyCauses = _causeRows.Take(20).Select(r => r.Cause).ToList();
        int unrankedTagRows = _causeRows.Count(r => r.Kind == CauseKind.Tag && r.Active && r.Cause.Length == 0);
        // The spawn storms Pool causes lists, each with the report folder its details open, if any: none with Reports only,
        // the CI UI test's choice, where a storm is found, listed and told from memory (ci/m4-ui.ps1).
        var stormRows = _causeRows.Where(r => r.Finding?.Kind == FindingKind.SpawnStorm).Select(r => new { title = r.What, folder = r.Folder }).ToList();
        SetView(false); // as the window opens again
        bool timerWhileVisible = _timer.Enabled;
        Hide();
        bool timerWhileHidden = _timer.Enabled;
        // The hide dropped the rows: shown again, Pool causes must list them again (the leak's incident at least).
        Show();
        _switch.ShowAdvanced(0);
        RefreshNow(force: true);
        int rowsAfterHide = Rows(_causes);
        SetView(false);
        int chartPoints = _chart.PointCount; // read again since the hide: the graph is drawn from them
        Hide();
        int chartPointsWhileHidden = _chart.PointCount, taskRowsWhileHidden = _tasksTab.Rows.Count, taskListRowsWhileHidden = _tasksTab.View.List.Items.Count; // the hide dropped them
        return new
        {
            simple,
            status = _headerView.Facts.Spoken, statusKind = _statusKind.ToString(), chartPoints, chartPointsWhileHidden, taskRowsWhileHidden, taskListRowsWhileHidden,
            growth = _growth.Texts,
            chartTitle = _chart.LastTitle, chartBand = _chart.BandWords,
            tabs = _detailsPages.Select(p => p.Text).ToList(),
            buttons = advancedButtons,
            watches = advancedWatches,
            rows, causeKinds = kinds, detailsTitle, details = details.Length > 600 ? details[..600] : details,
            likelyCauses, unrankedTagRows, stormRows,
            identityKept, selectionKept, copyMatches, copiedSample = copied,
            layoutProblems = layout, layoutProblemsAtMinimumSize = layoutAtMinimum, settingsLayoutProblems = settingsLayout, settingsForm,
            size = new { width = size.Width, height = size.Height, dpi = DeviceDpi },
            timerWhileVisible, timerWhileHidden, rowsAfterHide,
        };
    }

    private string[] VisibleWatches() => _sidebar.VisibleWatches();

    /// <summary>
    /// CI: text that does not fit, controls outside their parent or on a sibling (<see cref="ClippedControls"/>), the status
    /// line cut off, and the chart's text overlapping (its title, legend and axis labels). Empty when the window is clean.
    /// </summary>
    internal List<string> LayoutProblems()
    {
        PerformLayout();
        _chart.Refresh(); // paint now, so the chart's layout is the current one
        if (Current.ShowsGraph && IsAdvanced) _growth.Refresh();
        _headerView.Refresh();
        var p = new List<string>();
        if (Current.ShowsGraph)
        {
            if (IsAdvanced && _growth.NeededHeight > _growth.Height + 1) p.Add($"the growth and clear stats need {_growth.NeededHeight} px, have {_growth.Height}");
            int need = _headerView.NeededHeight(_headerView.Width);
            if (need > _headerView.Height + 1) p.Add($"the header's facts need {need} px, have {_headerView.Height}");
            p.AddRange(_headerView.Problems());
            if (_header.Bottom > ClientSize.Height || _headerView.Width < S(200)) p.Add($"the header does not fit ({_header.Bounds}, facts {_headerView.Bounds})");
        }
        ClippedControls(this, p);
        if (Current.ShowsGraph && _chart.LastLayout is { } l) p.AddRange(l.Problems().Select(x => "chart: " + x));
        return p;
    }

    /// <summary>
    /// Visible controls outside their parent or over a sibling (<see cref="OverlappingSiblings"/>), and buttons, check
    /// boxes and labels whose text does not fit (CI). A parent that scrolls (AutoScroll: About on a screen too short for
    /// it) may hold controls above or below what it shows, as the user scrolls to them; never beside it, as no PoolWatch
    /// window scrolls sideways. <paramref name="shown"/> says which controls count (default: those visible now); in a
    /// window that is not shown none is visible, so a test passes each control's own visibility instead.
    /// </summary>
    internal static void ClippedControls(Control parent, List<string> p, Func<Control, bool>? shown = null)
    {
        shown ??= c => c.Visible;
        bool scrolls = parent is ScrollableControl { AutoScroll: true };
        OverlappingSiblings(parent, p, shown);
        foreach (Control c in parent.Controls)
        {
            if (!shown(c)) continue;
            var area = parent.ClientRectangle;
            if (c.Left < -1 || c.Right > area.Width + 1 || (!scrolls && (c.Top < -1 || c.Bottom > area.Height + 1)))
                p.Add($"{Describe(c)} at {c.Bounds} is outside {Describe(parent)} ({area.Size})");
            // (A label with a maximum width wraps by design: its height follows its text.)
            if (c is Button or CheckBox || c is Label { AutoSize: true, MaximumSize.Width: 0 })
            {
                var pref = c.GetPreferredSize(Size.Empty);
                if (pref.Width > c.Width + 1 || pref.Height > c.Height + 1) p.Add($"{Describe(c)} needs {pref}, has {c.Size}");
            }
            if (c is WrapLabel w && w.NeededHeight > w.Height + 1) p.Add($"{Describe(c)} needs {w.NeededHeight} px, has {w.Height}");
            if (c is Panel or TabControl or GroupBox or SplitContainer) ClippedControls(c, p, shown);
        }
    }

    /// <summary>
    /// Shown children of <paramref name="parent"/> that lie on each other, by more than a pixel each way, each pair once:
    /// one drawn over the other, as a docked line once lay over the title above it. A tab control's pages share its area
    /// and show one at a time, so they are not checked against each other. <paramref name="shown"/> says which controls
    /// count, as for <see cref="ClippedControls"/>; <paramref name="checkedElsewhere"/>, a pair that the caller checks more
    /// strictly itself, so it is named once.
    /// </summary>
    internal static void OverlappingSiblings(Control parent, List<string> p, Func<Control, bool> shown, Func<Control, Control, bool>? checkedElsewhere = null)
    {
        if (parent is TabControl) return;
        var children = parent.Controls.Cast<Control>().Where(c => shown(c) && c.Width > 0 && c.Height > 0).ToList();
        for (int i = 0; i < children.Count; i++)
            for (int j = i + 1; j < children.Count; j++)
                if (Rectangle.Intersect(children[i].Bounds, children[j].Bounds) is { Width: > 1, Height: > 1 } both && checkedElsewhere?.Invoke(children[i], children[j]) != true)
                    p.Add($"{Describe(children[i])} at {children[i].Bounds} and {Describe(children[j])} at {children[j].Bounds} overlap by {both.Size} in {Describe(parent)}");
    }

    private static string Describe(Control c) => $"{c.GetType().Name} \"{(c.Text.Length > 40 ? c.Text[..40] + "…" : c.Text)}\"";

    /// <summary>
    /// CI/README screenshots: the Simple view as the window opens, the Advanced view with the top cause selected, Services,
    /// Tasks and startup apps with its top row selected, and Settings with its Advanced grid.
    /// </summary>
    public List<string> Screenshots(string dir)
    {
        var files = new List<string>();
        void Shot(Control c, string name) => files.Add(SmokeShots.Save(c, dir, name, _engine.Paths.Guard));
        _switch.ShowAdvanced(0);
        _causes.SelectedItems.Clear();
        RefreshNow(force: true);
        // The background ranking spaces its work out (RankPlan); for the screenshots, rank every listed tag now.
        _rankings.RankNow(tag => TagViewBuilder.Build(_analysis, _engine.Registry, tag), _leadTag is { } lead ? _rankTags.Prepend(lead) : _rankTags);
        _statusSamples = -1;
        SetView(false);
        Shot(this, "1-simple-view.png");
        SetView(true);
        if (_causes.Items.Count > 0) { _causes.Items[0].Selected = true; ShowCauseDetails(); }
        Shot(this, "2-advanced-view.png");
        _switch.ShowAdvanced(1);
        RefreshNow(force: true);
        // The services list loads in the background: wait for it (at most 20 s) so the shot shows it.
        for (int i = 0; i < 200 && !_servicesTab.Loaded; i++) { Application.DoEvents(); Thread.Sleep(100); }
        Shot(this, "3-services.png");
        _switch.ShowAdvanced(2);
        RefreshNow(force: true);
        for (int i = 0; i < 200 && !_tasksTab.Loaded; i++) { Application.DoEvents(); Thread.Sleep(100); }
        _tasksTab.SelectFirst(); // the detail panel shows the top row
        Shot(this, "3b-tasks-and-startup-apps.png");
        _switch.ShowAdvanced(0);
        using (var settings = _context.NewSettings())
        {
            settings.StartPosition = FormStartPosition.CenterParent;
            settings.Show(this);
            Shot(settings, "4-settings.png");
            settings.Hide();
            var advanced = settings.Advanced;
            advanced.Show(this);
            Shot(advanced, "5-settings-advanced.png");
            advanced.Hide();
        }
        return files;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            if (_chart.Parent is null) _chart.Dispose();
            _soakTimer?.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Where a view of the main window offers the token-leak guard (<see cref="MainForm.TokenGuardOfferIn"/>).</summary>
internal enum TokenGuardOffer { Card, Settings }
