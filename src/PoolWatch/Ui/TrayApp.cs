using PoolWatch.Analysis;
using PoolWatch.Core.Detection;
using PoolWatch.Engine;
using PoolWatch.Engine.Changes;
using PoolWatch.Native;
using PoolWatch.Ui.Setup;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.Ui;

/// <summary>
/// The tray app: an icon coloured by state (grey while starting, then green / amber / red; amber also while the token-leak
/// guard says this sign-in is not protected, with a line that says so in the tooltip and at the top of the menu, and a
/// click on the icon or on that menu line turns it on: <see cref="GuardTray"/>) with the paged + non-paged totals in its
/// tooltip, a notice when an incident opens, or once it turns red (as Settings' Notifications choice lets it:
/// <see cref="Core.Settings.PoolNotices"/>, <see cref="IncidentNotices"/>),
/// and the main window on demand: a click on any of its notices opens it, unless the notice offers a place of its own
/// (<see cref="BalloonClick"/>), and so does a second start of PoolWatch (<see cref="ShowSignal"/>). The icon comes back
/// after Explorer restarts (<see cref="TaskbarWatch"/>). Until the first setup is done,
/// setup is the way in: it opens by itself at every start, and anything that would show the main window brings setup
/// instead (<see cref="FirstRunGate"/>); once it is done, while what PoolWatch keeps on disk was never chosen (after an
/// upgrade from 1.0.0-beta.2), setup's Records step opens alone at each start; and while the urgent clear is still to
/// be chosen after an upgrade with automatic clearing on, its question asks once at the start
/// (<see cref="UrgentQuestion"/>). Its menu opens Settings in either view,
/// runs setup again and opens Active changes, says when a newer release is out (update notices, information
/// only), and holds the tools that are not on the main window (DESIGN.md section 11): Capture now, Since boot report,
/// Open incident folder, Export vendor bundle, Copy latest incident summary, the clear-task removals (shown only while
/// there is something to remove), Report an issue and About. It is the shell setup and the suggestions call
/// (<see cref="IShell"/>): one of each window at a time, and the token-leak guard's sign-in check with its notices.
/// Once setup was completed, it also looks for the token leak every 30 minutes while the window is hidden
/// (<see cref="WatchTokenLeak"/>: the check-only test, which changes nothing), and says so when it finds it with the
/// guard off; a click shows where the window offers the guard. The installer's exit signal ends it cleanly.
/// </summary>
internal sealed class TrayApp : ApplicationContext, IShell
{
    private readonly MonitorEngine _engine;
    private readonly AnalysisPipeline _analysis;
    private readonly UiActions _actions;
    private readonly ViewState? _view;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10_000 };
    /// <summary>The token-leak watch's slow beat in the tray (<see cref="TokenLeakWatchEvery"/>; <see cref="WatchTimer"/>).</summary>
    private readonly System.Windows.Forms.Timer _watchTimer;
    private readonly SynchronizationContext _ui;
    private MainForm? _form;
    private readonly OpeningFeedback _opening = new();
    private TrayState _state = (TrayState)(-1);
    private readonly Action<Core.Incidents.Incident, Core.Detection.Alert> _onOpened;
    private readonly Microsoft.Win32.SessionEndingEventHandler _onSessionEnding;
    private readonly Action<Core.Experiments.ExperimentStep> _onExperiment;
    private readonly HotkeyWindow _hotkey;
    private readonly ToolStripMenuItem _experimentItem;
    private readonly IDisposable? _exitSignal;
    private readonly LiveSettings _live;
    /// <summary>Update notices (none in the CI UI test): started once the setup guide has been completed.</summary>
    private readonly UpdateCheck? _updates;
    /// <summary>The CI UI test's sample release (<see cref="ShowSampleUpdate"/>); null otherwise.</summary>
    private UpdateRelease? _sampleUpdate;
    private bool _markOpen;
    private GuardNotices? _guardNotices;
    /// <summary>The guard-notices mark of this app's session (<see cref="TokenLeakGuard.HoldGuardNoticesMark"/>), held from the first <see cref="StartTokenGuard"/> until this app exits.</summary>
    private Mutex? _guardNoticesMark;
    private SetupWizardForm? _guide;
    private LocalPreparationForm? _storageWatch;
    private readonly PreparationTray? _preparation;
    /// <summary>Where each way into the app leads: setup until it was completed once (never in the CI UI test).</summary>
    private readonly FirstRunGate _gate;
    private ActiveChangesForm? _activeChanges;
    /// <summary>The AppData links window, one at a time (<see cref="ShowAppDataLinks"/>).</summary>
    private AppDataLinksForm? _appDataLinks;
    /// <summary>What the tray has told about once in this run, back under AppData after PoolWatch fixed it (<see cref="WatchAppDataLinks"/>), by row.</summary>
    private readonly HashSet<string> _linksTold = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Settings, one at a time, from the tray menu and the Advanced view's Settings button (<see cref="ShowSettings"/>).</summary>
    private readonly SettingsWindow _settings;
    /// <summary>What a click on the latest notice opens: the main window, or Active changes or the token-leak guard where that notice offers it.</summary>
    private readonly BalloonClick _balloonClick;
    /// <summary>Which kernel pool notices show, once each episode of an incident: as it opens, or once it turns red (<see cref="IncidentNotices"/>).</summary>
    private readonly IncidentNotices _notices;
    /// <summary>The non-paged pool's notice, which stays on screen until it is closed (<see cref="StayingNotice"/>).</summary>
    private readonly StayingNotice _staying;
    /// <summary>The urgent clear's question after an upgrade, asked at the start while it is due (<see cref="UrgentQuestion"/>).</summary>
    private readonly UrgentQuestion _urgentQuestion;
    /// <summary>A second start of PoolWatch shows the window (none in the CI UI test, or when its event could not be made).</summary>
    private readonly IDisposable? _showSignal;
    /// <summary>
    /// Adds the tray icon again when Explorer says its taskbar is in place: once at the first such message of a run that
    /// finds a taskbar, and then when the taskbar is another window (Explorer restarted).
    /// </summary>
    private readonly TaskbarWatch _taskbar;
    /// <summary>The token-leak guard in the tray while this sign-in is not protected: the amber dot, its line, and a click that turns it on.</summary>
    private readonly GuardTray _guardTray;
    public bool TokenProtectionLost { get; private set; }
    /// <summary>Windows' setting-change message, passed to the token-leak guard (<see cref="TokenLeakGuard.SettingChanged"/>).</summary>
    private readonly Microsoft.Win32.UserPreferenceChangedEventHandler _onSettingChange;
    /// <summary>PoolWatch's windows other than the main one: when one stops showing, its memory is given back (<see cref="OtherWindows"/>).</summary>
    private readonly OtherWindows _otherWindows;
    /// <summary>The UI thread's idle, where <see cref="_otherWindows"/> looks.</summary>
    private readonly EventHandler _onIdle;

    /// <summary>The state the tray icon currently shows.</summary>
    public TrayState IconState => _state;

    /// <param name="showWindow">Open the main window now (not when started at sign-in with --tray).</param>
    /// <param name="smoke">The CI UI test: the window opens in the Simple view and keeps no view choice, the guide does not open by itself.</param>
    public TrayApp(MonitorEngine engine, AnalysisPipeline analysis, LiveSettings live, ChangeLedger ledger, bool showWindow, bool smoke)
    {
        _engine = engine;
        _analysis = analysis;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _actions = new UiActions(engine, analysis, _ui);
        _view = smoke ? null : new ViewState(engine.Paths, engine.Log);
        _live = live;
        // A click on a notice: what that notice offers, else the main window (also a click from the notification centre).
        _balloonClick = new BalloonClick(ShowWindow, engine.Log.Info);
        _notices = new IncidentNotices(analysis.Knowledge.Lookup, () => engine.Services, engine.Log.Info, tag => analysis.Detector.NonPagedRisers.Contains(tag));
        _staying = new StayingNotice(ShowMemoryFromNotice, engine.Log.Info);
        _urgentQuestion = new UrgentQuestion(live, engine.Log.Info);
        Setup =new SetupContext(engine, analysis, _actions, live, ledger, this, smoke, new UpdateSwitch(live));
        if (!smoke)
            _preparation = new(engine.Paths, () => Setup.Probe.CachedForPreparation(Environment.OSVersion.Version.Build),
                () => PreparationTray.Load(engine.Latest?.TickMs, Environment.TickCount64,
                    _live.Running.SampleIntervalSeconds, UiData.SaturatedBusiest(_analysis) is not null));
        _settings = new SettingsWindow(Setup.NewSettings, ShowSettingsDialog, Bring);
        if (!smoke)
        {
            // The check reads the setting at each wake, so turning notices off or on needs no call here.
            _updates = new UpdateCheck(engine.Paths, engine.Log, () => live.Running.CheckForUpdates);
            _updates.Found += _ => _ui.Post(_ => _form?.ShowUpdate(UpdateToShow), null);
        }
        var guard = analysis.Diagnostics.Guard;
        _guardTray = new GuardTray(guard.NotProtectedNow, () => guard.TurnOnFromTray(_guardNotices), UpdateIcon);
        var menu = _menu;
        // The token-leak guard's line, at the top only while this sign-in is not protected (GuardTray): a click turns it on.
        var guardLine = new ToolStripMenuItem(GuardTray.Line, null, (_, _) => _ = _guardTray.Clicked()) { Visible = false };
        var guardRule = new ToolStripSeparator { Visible = false };
        menu.Items.Add(guardLine);
        menu.Items.Add(guardRule);
        menu.Items.Add("Open AI Dev Companion", null, (_, _) => ShowWindow());
        // The tray and both main views share a single Settings window.
        menu.Items.Add(SettingsMenuItem, null, (_, _) => _actions.Guarded(null, "Settings", ShowSettings));
        menu.Items.Add(FirstRunGate.MenuItem, null, (_, _) => OpenGuide());
        _preparation?.AddMenu(menu, OpenStorage);
        menu.Items.Add("Active changes...", null, (_, _) => OpenActiveChanges());
        // Shown only once a look found the Claude or Codex desktop app installed: the links under AppData that leak inside them.
        var appDataLinks = new ToolStripMenuItem(AppDataLinksMenuItem, null, (_, _) => _actions.Guarded(null, "Links under AppData", ShowAppDataLinks)) { Visible = false };
        menu.Items.Add(appDataLinks);
        // "PoolWatch 1.2.0 is available": shown only while a newer release is out; it opens that release's page.
        var update = new ToolStripMenuItem("", null, (_, _) => _actions.Guarded(null, "Open the release page", () =>
        {
            if (UpdateToShow is { } r) UiActions.OpenWebPage(r.PageUrl);
        })) { Visible = false };
        menu.Items.Add(update);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Capture now", null, (_, _) => _actions.Guarded(null, "Capture now", () =>
        {
            var i = _analysis.CaptureNow();
            string what = Core.Incidents.CaptureGovernor.ScopeFor(Core.Incidents.CaptureSource.Manual, _engine.Settings).Describe();
            Balloon(MemoryWatchTitle("Capture now"), i is null ? "A capture is already running." : $"Capture started ({what}): {i.Id}", onClick: ShowMemoryFromNotice);
        }));
        menu.Items.Add("Since boot report", null, (_, _) => _actions.Guarded(null, "Since boot", () => _actions.SinceBoot(null)));
        menu.Items.Add("Open incident folder", null, (_, _) => _actions.OpenIncidentFolder());
        menu.Items.Add("Export vendor bundle...", null, (_, _) => _actions.Guarded(null, "Export vendor bundle", () => _actions.ExportVendorBundle(null)));
        menu.Items.Add("Copy latest incident summary", null, (_, _) => _actions.Guarded(null, "Copy summary", () => _actions.CopyLatestIncidentSummary(null)));
        menu.Items.Add(new ToolStripSeparator());
        _hotkey = new HotkeyWindow(engine.Settings.MarkHotkey, Mark);
        menu.Items.Add(new ToolStripMenuItem("Mark...", null, (_, _) => Mark()) { ShortcutKeyDisplayString = _hotkey.Registered ? _hotkey.Text : null });
        _experimentItem = new ToolStripMenuItem("Experiment...", null, (_, _) => ToggleExperiment());
        menu.Items.Add(_experimentItem);
        var clearLag = new ToolStripMenuItem("Experiment: lag before / after a clear", null, (_, _) => StartClearExperiment());
        menu.Items.Add(clearLag);
        menu.Items.Add(new ToolStripSeparator());
        // Shown only while there is something to remove (they were toolbar buttons that appeared the same way).
        var removeLegacy = new ToolStripMenuItem("Remove my clear task...", null, (_, _) => _actions.Guarded(null, "Remove task", () => _actions.RemoveLegacyTask(null)))
            { ToolTipText = "Shows your own clear task (a scheduled task that runs RAMMap with an -E option) and removes it after you say yes; RAMMap itself stays in place" };
        var removeOld = new ToolStripMenuItem("Remove old clear-cache tasks...", null, (_, _) => _actions.Guarded(null, "Remove old clear-cache tasks", () => _actions.RemoveOldClearTasks(null)))
            { ToolTipText = @"An older PoolWatch installed two SYSTEM tasks (\PoolWatch\Clear cache ...) for Clear cache; they are no longer used. Removes them after you say yes." };
        menu.Items.Add(removeLegacy);
        menu.Items.Add(removeOld);
        menu.Items.Add("Report an issue...", null, (_, _) => _actions.Guarded(null, "Report an issue", () => _actions.ReportIssue(null)));
        menu.Items.Add("About AI Dev Companion", null, (_, _) => _actions.About(null));
        menu.Opening += (_, _) =>
        {
            guardLine.Visible = guardRule.Visible = _guardTray.NotProtected;
            bool active = _analysis.Diagnostics.AnyExperimentActive;
            _experimentItem.Text = active ? "Stop experiment" : "Experiment...";
            clearLag.Enabled = !active;
            removeLegacy.Visible = _actions.LegacyTaskPresent;
            removeOld.Visible = _actions.OldTasksPresent;
            appDataLinks.Visible = Setup.AppDataLinks.Last?.Applies == true;
            var newer = UpdateToShow;
            update.Visible = newer is not null;
            update.Text = newer?.Text ?? "";
        };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "AI Dev Companion: starting", Icon = TrayIcons.Starting };
        _icon.DoubleClick += (_, _) => ShowWindow();
        // A click on the icon itself turns the token-leak guard on while this sign-in is not protected (GuardTray); else nothing.
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _ = _guardTray.Clicked(); };
        _icon.BalloonTipClicked += (_, _) => _balloonClick.Clicked();
        _icon.BalloonTipClosed += (_, _) => _balloonClick.Closed();
        // Raised on the sampler's thread under the history lock: the notice is worded here, from the incident as it is now,
        // as the Notifications setting is now (Settings' Save changes it at once), and only the words go to the UI thread.
        // A click on it opens the main window (a notice with no place of its own); the non-paged pool's stays on screen
        // until it is closed, with a button that opens it (Notify). One that turns red later is told by UpdateIcon, when
        // "Only when it needs attention" is chosen.
        _onOpened = (inc, _) =>
        {
            if (_notices.Opened(inc, _live.Running.PoolNotices) is { } notice) _ui.Post(_ => Notify(notice), null);
        };
        _analysis.Incidents.Opened += _onOpened;
        _onExperiment = step => _ui.Post(_ => Balloon("Experiment", step.Prompt, step.Phase == Core.Experiments.ExperimentPhase.Done ? 20_000 : 10_000), null);
        _analysis.Diagnostics.ExperimentStep += _onExperiment;
        if (Core.Experiments.Hotkey.Parse(engine.Settings.MarkHotkey) is not null && !_hotkey.Registered)
            engine.Log.Info($"mark hotkey {engine.Settings.MarkHotkey} is held by another app; use the tray Mark item");
        // Shutdown / logoff, and the installer's exit signal: exit cleanly so open incidents are closed and written.
        _onSessionEnding = (_, _) => ExitThread();
        Microsoft.Win32.SystemEvents.SessionEnding += _onSessionEnding;
        // Windows' setting-change message (WM_SETTINGCHANGE), on the window SystemEvents keeps for this app: the token-leak
        // guard looks at its setting then, so a set-back is kept with the program in front as PoolWatch saw it.
        _onSettingChange = (_, _) => guard.SettingChanged();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += _onSettingChange;
        _exitSignal = ExitSignal.Listen(() => _ui.Post(_ => ExitThread(), null), engine.Log.Info);
        // A second start of PoolWatch in this session (from the Start menu, or Windows starting it for a click on a notice
        // in the notification centre) shows the window instead of saying "already running" (never in the CI UI test).
        _showSignal = smoke ? null : ShowSignal.Listen(() => _ui.Post(_ => ShowWindow(), null), engine.Log.Info);
        // Explorer's taskbar is in place: it gets the icon again, once at the first such message of this run (the icon
        // made visible above may not have taken: no taskbar yet, or one not ready, at sign-in) and then whenever the
        // taskbar is another window, as after a restart of Explorer (the message that says so is let through to this
        // elevated app's own window for it).
        _taskbar = new TaskbarWatch(AddIconAgain);
        if (!_taskbar.Allowed) engine.Log.Info("the tray icon may not come back after Explorer restarts: Windows would not let its message through");
        // Tray refresh every 10 s: the pool's state and the guard's setting, two cheap reads (no painting, no animation).
        _timer.Tick += (_, _) => UpdateIcon();
        _timer.Tick += (_, _) => PreparationTick();
        _timer.Start();
        UpdateIcon();
        // Each of PoolWatch's windows other than the main one (About, Report an issue, Active changes, Settings and its
        // Advanced grid, setup, and every other): once one stops showing, the next sample gives back what building it touched,
        // as when the main window hides.
        _otherWindows = new OtherWindows(() => OtherWindows.Shown(Application.OpenForms, _form), engine.ReleaseMemory);
        _onIdle = (_, _) => _otherWindows.Look();
        Application.Idle += _onIdle;
        // Until setup was completed once, it opens on its own at every start (started at sign-in too), and the main window
        // waits for it. The update check starts once setup has been completed, so the owner has seen its switch first.
        // Once setup was completed (1.0.0-beta.2's included) but what PoolWatch keeps on disk was never chosen, the Records
        // step opens alone at each start until its Done, or a Settings save that changes the record mode or the cleanup
        // days; meanwhile Reports only, the default, is in force.
        _gate = new FirstRunGate(completed: () => Setup.Store.GuideCompleted, smoke: smoke, openSetup: OpenGuide, showMain: ShowMain,
            switchToAdvanced: tab => Form.ShowAdvanced(tab), switchView: advanced => Form.ShowView(advanced),
            rememberView: advanced => _view?.Remember(advanced), startUpdates: () => _updates?.Start(),
            recordsChosen: () => Setup.Store.RecordsChosen, openRecords: OpenRecords,
            recordsOpen: () => _guide is { IsDisposed: false, RecordsOnly: true }, selectMemory: SelectMemoryArea);
        _gate.Start(showWindow);
        _preparation?.Initialise();
        // After an upgrade from a version without the urgent clear, it is off until it is chosen: with automatic clearing
        // on, a question asks once at this start (Turn on, Leave off, Decide later), once setup was completed; never in the
        // CI UI test.
        _urgentQuestion.AtStart(Setup.Store.GuideCompleted, smoke);
        // The token-leak watch also runs while the window is hidden (never in the CI UI test, where it refuses anyway).
        _watchTimer = WatchTimer(smoke, () => { WatchTokenLeak(); WatchAppDataLinks(); });
        if (!smoke) WatchAppDataLinks();
    }

    /// <summary>How often the tray's token-leak watch looks in (the main window looks in as well while it shows).</summary>
    internal static readonly TimeSpan TokenLeakWatchEvery = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The tray's token-leak watch beat: every <see cref="TokenLeakWatchEvery"/>, <paramref name="tick"/>; started at once,
    /// except in the CI UI test (<paramref name="smoke"/>), where it is never started. The caller stops and disposes it.
    /// </summary>
    internal static System.Windows.Forms.Timer WatchTimer(bool smoke, Action tick)
    {
        var timer = new System.Windows.Forms.Timer { Interval = (int)TokenLeakWatchEvery.TotalMilliseconds };
        if (smoke) return timer;
        timer.Tick += (_, _) => tick();
        timer.Start();
        return timer;
    }

    /// <summary>
    /// The tray's notice when the watch found the leak and the guard is off: a click opens the window on the guard as its
    /// view offers it (<see cref="MainForm.ShowTokenGuardOffer"/>).
    /// </summary>
    internal const string TokenLeakFoundNotice = "AI Dev Companion found the Windows token leak on this PC. Click here to see the guard that stops it.";

    /// <summary>That notice's title.</summary>
    internal const string TokenLeakFoundTitle = MemoryWatchPrefix + "Windows token leak found";

    /// <summary>Whether the tray's watch looks in now: once setup was completed, and only where the check could run at all.</summary>
    internal static bool WatchFromTray(bool setupCompleted, Core.Setup.TokenLeakStatus? leak) =>
        setupCompleted && leak == Core.Setup.TokenLeakStatus.NeedsTest;

    /// <summary>The notice after a check the watch started: only when it found the leak and the guard is still off.</summary>
    internal static string? WatchNotice(Core.TokenGuard.LeakVerdict? verdict, bool guardOn) =>
        verdict == Core.TokenGuard.LeakVerdict.Leak && !guardOn ? TokenLeakFoundNotice : null;

    /// <summary>
    /// The facts the tray's watch looks at: the last scan's; when there are none once setup was completed (after an
    /// upgrade, an older PoolWatch's cache is not read), a scan of its own, so the watch does not wait for the window to be
    /// shown. Before setup was completed, none (setup reads the PC itself).
    /// </summary>
    internal static async Task<Core.Setup.EnvironmentFacts?> FactsForWatch(bool setupCompleted, Engine.Setup.EnvironmentProbe probe) =>
        probe.Last ?? (setupCompleted ? await probe.ScanAsync() : null);

    /// <summary>
    /// The token-leak watch from the tray (<see cref="RecommendationActions.WatchTokenLeak"/>): a check it starts runs in
    /// the background and changes nothing; when it finds the leak, the tray says so and a click opens the window on the
    /// guard (<see cref="ShowTokenGuard"/>). Anything that goes wrong is logged, never shown.
    /// </summary>
    private async void WatchTokenLeak()
    {
        try
        {
            var facts = await FactsForWatch(Setup.Store.GuideCompleted, Setup.Probe);
            if (!WatchFromTray(Setup.Store.GuideCompleted, facts?.TokenLeak)) return;
            if (Setup.Recommendations.WatchTokenLeak(Setup.Inputs()) is not { } check) return;
            await check;
            if (WatchNotice(Setup.Recommendations.LeakTestNow, _live.Running.TokenGuardEnabled) is { } notice) Balloon(TokenLeakFoundTitle, notice, 10_000, ShowTokenGuard);
        }
        catch (Exception ex)
        {
            try { _engine.Log.Info("the token-leak watch did not finish: " + ex.Message); } catch { }
        }
    }

    /// <summary>
    /// The token-leak notice was clicked: the window (setup while it was never completed), then the guard as the window's
    /// view offers it, once the window shows (the Simple view's card, or Settings in the Advanced view). Nothing is turned on.
    /// </summary>
    private void ShowTokenGuard() => OpenWindow(() => _gate.ShowTokenGuard(OfferTokenGuard));

    private void OfferTokenGuard()
    {
        if (_form is { Visible: true, IsDisposed: false } form) form.BeginInvoke(form.ShowTokenGuardOffer);
    }

    /// <summary>What the setup guide and the suggestions use (made once).</summary>
    public SetupContext Setup { get; }

    public MainForm Form => _form ??= new MainForm(Setup, _view, () => UpdateToShow);

    /// <summary>The newer release to tell the owner about: read each time (a release taken back changes it), and none while notices are off.</summary>
    private UpdateRelease? UpdateToShow => _sampleUpdate ?? ToShow(_live.Running, _updates?.Available);

    /// <summary>A newer release is told about only while update notices are on in <paramref name="running"/>.</summary>
    internal static UpdateRelease? ToShow(Core.Settings running, UpdateRelease? available) => running.CheckForUpdates ? available : null;

    /// <summary>
    /// CI UI test: the window and the tray tell about <paramref name="release"/> in the check's place (the test never asks
    /// GitHub), so a refresh while the screenshot is drawn keeps the notice. The sample skips the update-notices setting
    /// (CI turns notices off), so it shows whatever the setting: <see cref="UpdateToShow"/> must return it first.
    /// </summary>
    internal void ShowSampleUpdate(UpdateRelease release)
    {
        _sampleUpdate = release;
        Form.ShowUpdate(UpdateToShow);
    }

    /// <summary>What the main window's Pool causes rankings hold, for PoolWatch's own cost report (any thread; none before the window was made).</summary>
    public (int rankings, int owners, int ownerMembers, int events) RankingsHeld() => _form?.Rankings.Held() ?? default;

    /// <summary>Every item of the tray menu, by text (CI: what the main window gave up must still be reachable).</summary>
    public List<string> MenuItemTexts() => _menu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text ?? "").ToList();

    /// <summary>
    /// CI's UI run only (it throws anywhere else): the tray menu's Settings... clicked as a user would, the main window as it
    /// is then (hidden, in the Simple view). What the window it opened was, read once it
    /// shows (<see cref="TraySettingsCheck"/>): its title, whether it has a taskbar button and sits centred on its screen (its
    /// real place, as one opened from the tray with the main window hidden must, so it cannot get lost), and whether the main
    /// window showed meanwhile; then it is closed, and the click returns. When none shows within 10 s, every window the click
    /// opened is closed, and a failure the click's action raised is told here in place of its box (which would wait for a
    /// click nobody makes): either way the click returns, and the result says opened false and why (error), so the run fails
    /// its check instead of waiting until the job is stopped.
    /// </summary>
    internal object SettingsFromTrayForTest()
    {
        if (!Setup.Smoke) throw new InvalidOperationException("The tray's Settings check is for the CI UI run (--ui-smoke) only.");
        var before = Application.OpenForms.Cast<Form>().ToList();
        var check = new TraySettingsCheck(() => _settings.Open, form => form.Visible, () => Application.OpenForms.Cast<Form>().Except(before).ToList(), () => MainWindowIfShown is not null);
        using var timer = new System.Windows.Forms.Timer { Interval = TraySettingsCheck.TickMs };
        timer.Tick += (_, _) => { if (check.Tick()) timer.Stop(); };
        _actions.FailureTold = check.Failed;
        timer.Start();
        try
        {
            if (_menu.Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.Text == SettingsMenuItem) is { } item) item.PerformClick(); // returns once Settings closes
            else check.Failed($"the tray menu has no {SettingsMenuItem} item");
        }
        finally
        {
            timer.Stop();
            _actions.FailureTold = null;
        }
        return check.Result(simpleView: !Form.AdvancedView);
    }

    /// <summary>The main window, or setup while it was never completed (<see cref="FirstRunGate"/>).</summary>
    public void ShowWindow() => OpenWindow(_gate.ShowWindow);

    private void OpenWindow(Action open)
    {
        // Read the fields, not Form: its getter constructs the main window on first use.
        bool visible = _gate.UsesGuideForOpen ? _guide is { Visible: true } : _form is { Visible: true };
        _opening.Open(!Setup.Smoke && !visible, () => OpeningNotice.TryShow(_engine.Log.Info), open);
    }

    private void ShowMain()
    {
        Form.Show();
        if (Form.WindowState == FormWindowState.Minimized) Form.WindowState = FormWindowState.Normal;
        Form.Activate();
    }

    public void ShowMemoryWatch()
    {
        if (_storageWatch is { IsDisposed: false } storage) storage.Close();
        SelectMemoryArea();
        ShowMain();
    }

    private void ShowMemoryFromNotice() => OpenWindow(_gate.ShowMemory);

    private void SelectMemoryArea() => Form.ShowMemoryArea();

    private void OpenStorage()
    {
        if (_gate.UsesGuideForOpen) { ShowWindow(); return; }
        _actions.Guarded(null, "Storage Watch", ShowStorageWatch);
    }

    private void PreparationTick()
    {
        if (_preparation?.Tick(_storageWatch is { Visible: true },
                _guide is null && Setup.Store.GuideCompleted && Setup.Store.RecordsChosen &&
                _live.Running.CheckForStorageKnowledgeUpdates) is { } notice)
            Balloon("Storage Watch · Local Preparation", notice, onClick: OpenStorage);
    }

    public void ShowStorageWatch()
    {
        if (_preparation is null) return;
        if (_storageWatch is { IsDisposed: false } current) { Bring(current); return; }
        try
        {
            var form = _storageWatch = _preparation.Viewer();
            form.FormClosed += (_, _) =>
            {
                _storageWatch = null;
                _form?.RefreshNow();
            };
            Open(form);
        }
        catch
        {
            _storageWatch?.Dispose();
            _storageWatch = null;
            throw;
        }
    }

    /// <summary>The main window when it shows (a window opened from it sits on it), else null (the window gets a taskbar button).</summary>
    private Form? MainWindowIfShown => _form is { Visible: true } f ? f : null;

    /// <summary>Opens a window made for this opening (closing disposes it) over the main window when that shows.</summary>
    private void Open(Form form)
    {
        var owner = MainWindowIfShown;
        form.ShowInTaskbar = owner is null;
        if (owner is null) form.Show();
        else form.Show(owner);
    }

    /// <summary>Brings a window that is open already to the front, shown again if it was hidden with the main window.</summary>
    private static void Bring(Form form)
    {
        if (!form.Visible) form.Show();
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.Activate();
    }

    /// <summary>Setup from the menu, a first start or a way into the app before it was done: a failure to open it is shown, never thrown (PoolWatch keeps running).</summary>
    private void OpenGuide() => _actions.Guarded(null, "Set up AI Dev Companion", ShowGuide);

    /// <summary>
    /// Setup, one at a time, in a window of its own. When it closes, <see cref="FirstRunGate.SetupClosed"/> decides what
    /// follows: finished ("Open AI Dev Companion", it has marked itself completed), the app takes its choice and opens;
    /// cancelled (a re-run closed, or a first run the owner closed after saying yes), nothing more happens: PoolWatch keeps
    /// running in the tray, and while setup was never completed the next way into the window opens it again.
    /// </summary>
    private void ShowGuide()
    {
        if (_guide is { IsDisposed: false } open) { Bring(open); return; }
        bool advancedBefore = _view?.Advanced == true;
        _preparation?.HoldUpdates();
        bool first = !Setup.Store.GuideCompleted;
        var guide = _guide = new SetupWizardForm(Setup, firstRun: first, advanced: advancedBefore);
        guide.FormClosed += (_, _) =>
        {
            _guide = null;
            _gate.SetupClosed(guide.Finished, guide.Advanced, advancedBefore);
            if (PreparationProgress.Offer(first, guide.Finished, Setup.Store.RecordsChosen, Setup.Smoke))
                OpenStorage();
        };
        Open(guide);
    }

    /// <summary>The Records step alone, at a start after an upgrade (<see cref="FirstRunGate.Start"/>): a failure to open it is shown, never thrown.</summary>
    private void OpenRecords() => _actions.Guarded(null, "Set up AI Dev Companion", ShowRecords);

    /// <summary>
    /// The Records step alone, in setup's window (one setup window at a time: setup itself, from the menu, brings this one
    /// to the front while it is open). When it closes, <see cref="FirstRunGate.RecordsClosed"/> shows the main window when
    /// the start asked for it; Done has recorded the choice (setup.json), and without it the step opens again at the next start.
    /// </summary>
    private void ShowRecords()
    {
        if (_guide is { IsDisposed: false } open) { Bring(open); return; }
        var records = _guide = new SetupWizardForm(Setup, firstRun: false, advanced: _view?.Advanced == true, recordsOnly: true);
        records.FormClosed += (_, _) =>
        {
            _guide = null;
            _gate.RecordsClosed();
        };
        Open(records);
    }

    /// <summary>The setup guide's update switch: the setting itself, applied at once.</summary>
    private sealed class UpdateSwitch(LiveSettings live) : IUpdateCheck
    {
        public bool Enabled
        {
            get => live.Running.CheckForUpdates;
            set => live.Apply($"update notices {(value ? "on" : "off")} (setup)", s => s.CheckForUpdates = value);
        }
    }

    /// <summary>The tray menu's item that opens the AppData links window.</summary>
    internal const string AppDataLinksMenuItem = "Links under AppData...";

    /// <summary>
    /// The title of the tray's notice when something PoolWatch fixed for links under AppData is back (a tool put its link
    /// or its variable back); the notice names it (<see cref="Core.Links.LinkWords.CameBack"/>).
    /// </summary>
    internal const string LinksBackTitle = MemoryWatchPrefix + "A link under AppData is back";

    /// <summary>
    /// The look for links under AppData from the tray: at most once an hour (<see cref="Engine.AppDataLinkWatch.ScanIfOld"/>), once
    /// setup was completed. What PoolWatch fixed before that is back (a PATH entry it replaced or removed, a variable it set
    /// that points into AppData again: <see cref="Engine.AppDataLinkFinder.Back"/>) gets one notice in this run, naming it;
    /// a click opens the window, which offers the fix again. Anything that goes wrong is logged, never shown.
    /// </summary>
    private async void WatchAppDataLinks()
    {
        try
        {
            if (!Setup.Store.GuideCompleted || Setup.AppDataLinks.ScanIfOld() is not { } look) return;
            var scan = await look;
            var back = Engine.AppDataLinkFinder.Back(scan, Setup.Ledger.Records.All()).Where(f => _linksTold.Add(f.Key)).ToList();
            if (back.Count > 0) Balloon(LinksBackTitle, Core.Links.LinkWords.CameBack(back), 10_000, ShowAppDataLinks);
        }
        catch (Exception ex)
        {
            try { _engine.Log.Info("the look for links under AppData did not finish: " + ex.Message); } catch { }
        }
    }

    // ---------------------------------------------------------------- IShell

    public Task<StorageOverviewText> ReadStorageOverview() =>
        Task.FromResult(_preparation?.Overview ?? StorageOverviewText.Unavailable);

    /// <summary>The main window in Advanced view on a tab; before the first setup is done, setup (the view is not switched behind its back).</summary>
    public void ShowAdvanced(int tab) => _gate.ShowAdvanced(tab);

    public void ChangesMade() => _form?.ChangesMade();

    /// <summary>Active changes, one at a time (modeless: it reads its list off the UI thread).</summary>
    public void ShowActiveChanges()
    {
        if (_activeChanges is { IsDisposed: false } open) { Bring(open); return; }
        _activeChanges = new ActiveChangesForm(Setup.Ledger, _actions, ChangesMade);
        _activeChanges.FormClosed += (_, _) => _activeChanges = null;
        Open(_activeChanges);
    }

    public void ShowReport(string? incidentDir) => _actions.ReportIssue(MainWindowIfShown, incidentDir);

    /// <summary>The AppData links window, one at a time (modeless: it looks for the links off the UI thread).</summary>
    public void ShowAppDataLinks()
    {
        if (_appDataLinks is { IsDisposed: false } open) { Bring(open); return; }
        var view = new AppDataLinksView(Setup.AppDataLinks, Setup.LinkFixes, Setup.Smoke, line => _analysis.Diagnostics.RecordOwnerChange(line, null),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), () => AppDataLinksView.NtfcOf(_engine.Latest));
        _appDataLinks = new AppDataLinksForm(view);
        _appDataLinks.FormClosed += (_, _) => _appDataLinks = null;
        Open(_appDataLinks);
    }

    /// <summary>The tray menu's item that opens Settings, in both views (in the menu's style: "..." for a window to fill in).</summary>
    internal const string SettingsMenuItem = "Settings...";

    /// <summary>
    /// Settings, one at a time (<see cref="SettingsWindow"/>): the tray menu's Settings..., the Advanced view's Settings
    /// button and the token-leak notice in the Advanced view open the same window, and one asked for while it is open brings
    /// the one open to the front. It needs no finished setup: it opens no main window.
    /// </summary>
    public void ShowSettings() => _settings.Show();

    /// <summary>
    /// Settings as a dialog over the main window when that shows (as the Advanced view's button always had it); from the tray
    /// with the main window hidden or minimized (a dialog it owned would be hidden with it), on its own: centred on the
    /// screen, with a taskbar button, so it cannot get lost behind other windows (the tray's other windows have one then
    /// too). Returns once it closes.
    /// </summary>
    private void ShowSettingsDialog(Form settings)
    {
        var owner = MainWindowIfShown is { WindowState: not FormWindowState.Minimized } main ? main : null;
        settings.ShowInTaskbar = owner is null;
        if (owner is null) settings.StartPosition = FormStartPosition.CenterScreen;
        settings.ShowDialog(owner);
    }

    /// <summary>
    /// The token-leak guard's sign-in check now, with its notices (one set for the app; shown only when the guard needs the
    /// user's click): true when this sign-in is protected (Windows' setting is on) or needs no protection, false when it
    /// could not be protected yet (its notice says what to do). From the first such check until this app exits it holds the
    /// guard-notices mark of its session, so a token-leak test helper left running in that session by a PoolWatch that was
    /// stopped during its test takes its own "turn it on" prompt back: this guard's check asks for that click itself.
    /// </summary>
    public async Task<bool> StartTokenGuard()
    {
        var d = _analysis.Diagnostics;
        _guardNotices ??= new GuardNotices(_ui, () => d.Guard.TurnOnByOwner(_guardNotices!));
        _guardNoticesMark ??= TokenLeakGuard.HoldGuardNoticesMark(TokenLeakGuard.GuardNoticesMutexName);
        await d.StartTokenGuard(_guardNotices);
        return !d.Guard.WorkaroundWanted || TokenGuardNative.GetForegroundLockTimeout() == 0;
    }

    // ---------------------------------------------------------------- tools

    /// <summary>Tray Mark item and hotkey: a note on the timeline ("lag", "closed ChatGPT").</summary>
    public void Mark()
    {
        if (_markOpen) return;
        _markOpen = true;
        try
        {
            var when = DateTime.UtcNow; // the moment the owner noticed, not when they finished typing
            if (PromptDialog.Ask("AI Dev Companion mark", "Note for the timeline (e.g. \"lag\", \"closed ChatGPT\"):") is { } text &&
                _analysis.Diagnostics.AddMark(text, "tray", when) is { } f)
                Balloon("Timeline mark", $"Marked at {Fmt.Clock(when)}: {f.Title[6..]}");
        }
        finally { _markOpen = false; }
    }

    private void ToggleExperiment()
    {
        if (_analysis.Diagnostics.AnyExperimentActive) { _analysis.Diagnostics.CancelExperiment(); Balloon("Experiment", "Experiment cancelled."); return; }
        if (PromptDialog.AskExperiment(_engine.Settings.ExperimentPhaseMinutes) is not { } x) return;
        Balloon("Experiment", _analysis.Diagnostics.StartExperiment(x.app, TimeSpan.FromMinutes(x.minutes))
            ? $"Experiment with {x.app}: the baseline starts now. Leave {x.app} closed; AI Dev Companion tells you when to start it." : "An experiment is already running.");
    }

    /// <summary>The lag experiment's preset: lag as it is, then a clear, then lag again (phases of ExperimentPhaseMinutes).</summary>
    private void StartClearExperiment()
    {
        double m = _engine.Settings.ExperimentPhaseMinutes;
        Balloon("Experiment", _analysis.Diagnostics.StartExperiment(Core.Experiments.ClearLagExperiment.PresetName, TimeSpan.FromMinutes(m))
            ? $"Experiment: {m:0.#} min of lag measurements, then AI Dev Companion clears the standby cache and measures {m:0.#} min more." : "An experiment is already running.");
    }

    /// <summary>
    /// The icon's colour once there is a reading (grey until the first sample), amber over green too while the token-leak
    /// guard says this sign-in is not protected (<see cref="GuardTray"/>), and the totals in its tooltip, with the guard's
    /// line while it is not protected. Under Notifications' "Only when it needs attention", an open incident that turned
    /// red since it opened gets its notice now, once (<see cref="NoticesTurnedRed"/>).
    /// </summary>
    internal void UpdateIcon()
    {
        foreach (var notice in NoticesTurnedRed()) Notify(notice);
        var t = _engine.Latest?.Totals;
        bool guardNotProtected = _guardTray.NotProtected;
        TokenProtectionLost = guardNotProtected;
        var state = GuardTray.State(UiData.State(_analysis), guardNotProtected);
        if (t is not null && state != _state) { _icon.Icon = TrayIcons.For(state); _state = state; }
        string text = t is { } x ? $"AI Dev Companion: paged {Fmt.Bytes((long)x.CommittedPaged)}, non-paged {Fmt.Bytes((long)x.CommittedNonPaged)}" : "AI Dev Companion: starting";
        string? experiment = _analysis.Diagnostics.AnyExperimentActive ? _analysis.Diagnostics.ExperimentStatus().Replace("Experiment: ", "") : null;
        _icon.Text = GuardTray.Tooltip(text, guardNotProtected, experiment);
    }

    /// <summary>
    /// The notices of the open incidents that turned red since they opened, while the Notifications setting is "Only when
    /// it needs attention" (<see cref="IncidentNotices.TurnedRed"/>), under the history lock the incidents are read under.
    /// </summary>
    private IReadOnlyList<NoticeText> NoticesTurnedRed()
    {
        lock (_analysis.History.SyncRoot) return _notices.TurnedRed(_analysis.Incidents.Open, _live.Running.PoolNotices);
    }

    /// <summary>
    /// A kernel pool notice: the non-paged pool's, which stays (<see cref="NoticeText.Stays"/>), in its own window until it
    /// is closed (<see cref="StayingNotice"/>); any other by the clock. Both open Memory when clicked.
    /// </summary>
    private void Notify(NoticeText notice)
    {
        if (notice.Stays) _staying.Show(notice);
        else Balloon(MemoryWatchTitle(notice.Title), notice.Text, onClick: ShowMemoryFromNotice);
    }

    /// <summary>
    /// A notice in the tray from any thread about changes PoolWatch made by itself (a service profile applied at start): a
    /// click on it opens Active changes, which lists them, each with a way to put it back.
    /// </summary>
    public void NotifyChanges(string text) => _ui.Post(_ =>
    {
        ChangesMade();
        Balloon(ChangesTitle, text, 10_000, OpenActiveChanges);
    }, null);

    /// <summary>The title of the notice about changes PoolWatch made by itself at start (<see cref="NotifyChanges"/>).</summary>
    internal const string ChangesTitle = "Service Guard: Service profile at start";

    private const string MemoryWatchPrefix = "Memory Watch: ";

    internal static string MemoryWatchTitle(string title) => MemoryWatchPrefix + title;

    /// <summary>
    /// A notice by the clock (Windows 11 shows it as a toast, with PoolWatch's name and icon above it, so the title is the
    /// headline, never "PoolWatch" again), each cut to what a notice holds.
    /// </summary>
    /// <param name="onClick">What a click on this notice opens; null: the main window (a click on it never runs an older notice's).</param>
    private void Balloon(string title, string text, int ms = 5000, Action? onClick = null)
    {
        title = NoticeTitle(title);
        _balloonClick.Shown(title, onClick);
        _icon.BalloonTipTitle = title;
        _icon.BalloonTipText = text.Length > ProfileAtStart.MaxNotice ? text[..ProfileAtStart.MaxNotice] : text;
        _icon.ShowBalloonTip(ms);
    }

    /// <summary>A notice's title as it is shown: whole up to <see cref="PoolCauses.MaxNoticeTitle"/> characters, else cut there, marked "...".</summary>
    internal static string NoticeTitle(string title) =>
        title.Length <= PoolCauses.MaxNoticeTitle ? title : title[..(PoolCauses.MaxNoticeTitle - 3)].TrimEnd() + "...";

    /// <summary>
    /// What <see cref="TaskbarWatch"/> runs, at the first "TaskbarCreated" of a run that finds a taskbar and then when
    /// the taskbar window is another one, as after a restart of Explorer: the icon is added to the taskbar again, with
    /// its colour, tooltip and menu as they are (taken off what Windows still lists for it, then put on).
    /// </summary>
    private void AddIconAgain()
    {
        _engine.Log.Info("a message said the taskbar is in place: the tray icon is added to it again");
        _icon.Visible = false;
        _icon.Visible = true;
    }

    /// <summary>Opens Active changes from the tray (its menu, or a notice about changes): a failure is shown, never thrown.</summary>
    private void OpenActiveChanges() => _actions.Guarded(null, "Active changes", ShowActiveChanges);

    protected override void ExitThreadCore()
    {
        _exitSignal?.Dispose(); // first: a second request finds nothing to signal
        _showSignal?.Dispose(); // and a start from now on says "already running"
        _updates?.Dispose();
        _analysis.Incidents.Opened -= _onOpened; // the sampler may still raise it until the engine stops
        _analysis.Diagnostics.ExperimentStep -= _onExperiment;
        _hotkey.Dispose();
        Microsoft.Win32.SystemEvents.SessionEnding -= _onSessionEnding;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= _onSettingChange;
        Application.Idle -= _onIdle; // the event is the thread's, and holds this app until it is removed
        _timer.Stop();
        _timer.Dispose();
        _watchTimer.Stop();
        _watchTimer.Dispose();
        _taskbar.Dispose(); // before the icon goes, so it is never added again
        _staying.Close();
        _urgentQuestion.Close(); // no answer: asked about again at the next start
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _storageWatch?.Dispose();
        _preparation?.Dispose();
        _form?.Dispose();
        _guardNoticesMark?.Dispose();
        base.ExitThreadCore();
    }
}

/// <summary>
/// The first run, and where each way into the app leads. Until setup was completed once, it is the way in: it opens by
/// itself at every start (also when started at sign-in), the main window stays hidden, and anything that would show it
/// (Open PoolWatch, a double-click on the tray icon, a suggestion's way into the Advanced view) brings setup instead.
/// Setup finished: the app takes its Simple or Advanced choice, the update check starts and the main window opens.
/// Closed unfinished (a re-run closed, or a first run closed after a yes to its question): nothing happens, PoolWatch
/// keeps running in the tray, and a first run opens again at the next way in and the next start. Never in the CI UI
/// test, which opens the main window at once.
/// Once setup was completed but what PoolWatch keeps on disk was never chosen (an upgrade from 1.0.0-beta.2, whose setup
/// had no Records step), the Records step opens alone at each start, until its Done, or a Settings save that changes the
/// record mode or the cleanup days (<paramref name="recordsChosen"/>);
/// the main window, when requested, shows once that step closes. Another desktop request brings the open step forward.
/// Without a window: the tray app passes what each of those does, and the tests pass fakes.
/// </summary>
/// <param name="completed">Setup was completed once (read each time: finishing setup marks it).</param>
/// <param name="smoke">The CI UI test.</param>
/// <param name="openSetup">Opens setup, or brings the one open to the front.</param>
/// <param name="showMain">Shows the main window.</param>
/// <param name="switchToAdvanced">Switches the main window to its Advanced view on a tab (0 Pool causes, 1 Services, 2 Tasks and startup apps).</param>
/// <param name="switchView">Applies setup's detail preference to the main window's current area.</param>
/// <param name="rememberView">Keeps the view chosen in setup (true: Advanced) for the next start.</param>
/// <param name="startUpdates">Starts the update check (once; again does nothing).</param>
/// <param name="recordsChosen">What PoolWatch keeps on disk was chosen once (read each time: the Records step marks it). Null: always.</param>
/// <param name="openRecords">Opens the Records step alone, or brings the setup window open to the front.</param>
/// <param name="recordsOpen">Whether the Records step is already open.</param>
/// <param name="selectMemory">Selects Memory in the open main window.</param>
internal sealed class FirstRunGate(Func<bool> completed, bool smoke, Action openSetup, Action showMain, Action<int> switchToAdvanced, Action<bool> switchView,
    Action<bool> rememberView, Action startUpdates, Func<bool>? recordsChosen = null, Action? openRecords = null, Func<bool>? recordsOpen = null,
    Action? selectMemory = null)
{
    /// <summary>The tray menu's item that opens setup (again).</summary>
    public const string MenuItem = "Run setup again...";

    /// <summary>Setup comes first: it was never completed, and this is not the CI UI test.</summary>
    public static bool SetupFirst(bool setupCompleted, bool smoke) => !setupCompleted && !smoke;

    /// <summary>
    /// The Records step opens alone at this start: setup was completed, what PoolWatch keeps on disk was never chosen (an
    /// upgrade from 1.0.0-beta.2), and this is not the CI UI test.
    /// </summary>
    public static bool RecordsFirst(bool setupCompleted, bool recordsChosen, bool smoke) => setupCompleted && !recordsChosen && !smoke;

    private bool SetupFirstNow => SetupFirst(completed(), smoke);

    private bool RecordsOpenNow => !smoke && recordsOpen?.Invoke() == true;

    public bool UsesGuideForOpen => SetupFirstNow || RecordsOpenNow;

    /// <summary>The start asked for the main window, which waits for the Records step to close.</summary>
    private bool _mainAfterRecords;

    private Action? _guardOfferAfterRecords;
    private bool _memoryAfterRecords;

    /// <summary>
    /// The tray app starts: setup while it was never completed; else the Records step alone while no record mode was
    /// chosen (the main window, when it was asked for, once that closes); else the main window when it was asked for (not
    /// when started at sign-in). The update check starts only once setup was completed, so its switch was seen first.
    /// </summary>
    public void Start(bool showWindow)
    {
        if (SetupFirstNow) openSetup();
        else if (openRecords is not null && RecordsFirst(completed(), recordsChosen?.Invoke() ?? true, smoke))
        {
            _mainAfterRecords = showWindow;
            openRecords();
        }
        else if (showWindow) showMain();
        if (completed()) startUpdates();
    }

    /// <summary>The Records step alone closed (Done or not): the main window, when the start asked for it.</summary>
    public void RecordsClosed()
    {
        if (!_mainAfterRecords) return;
        _mainAfterRecords = false;
        var offer = _guardOfferAfterRecords;
        bool focusMemory = _memoryAfterRecords;
        _guardOfferAfterRecords = null;
        _memoryAfterRecords = false;
        ShowWindow(offer, focusMemory);
    }

    /// <summary>Brings setup forward while incomplete or while the Records step is open.</summary>
    public void ShowWindow() => ShowWindow(offer: null);

    internal void ShowTokenGuard(Action offer) => ShowWindow(offer, focusMemory: true);

    internal void ShowMemory() => ShowWindow(offer: null, focusMemory: true);

    private void ShowWindow(Action? offer, bool focusMemory = false)
    {
        if (SetupFirstNow) openSetup();
        else if (RecordsOpenNow && openRecords is not null)
        {
            _mainAfterRecords = true;
            _guardOfferAfterRecords ??= offer;
            _memoryAfterRecords |= focusMemory;
            openRecords();
        }
        else
        {
            // Select before showing or restoring, so the old page never starts a read.
            if (focusMemory) selectMemory?.Invoke();
            showMain();
            offer?.Invoke();
        }
    }

    /// <summary>A way into the Advanced view: setup instead while it was never completed (the view is not switched behind its back).</summary>
    public void ShowAdvanced(int tab)
    {
        if (SetupFirstNow)
        {
            openSetup();
            return;
        }
        switchToAdvanced(tab);
        showMain();
    }

    /// <summary>
    /// Setup closed. Finished: its Simple or Advanced choice is kept, the update check starts and the main window opens,
    /// switched to the view chosen now when it differs from the one it showed (an open main window shows the view chosen;
    /// one made now opens in it).
    /// Cancelled (a re-run closed, or a first run closed after a yes): nothing; PoolWatch keeps running in the tray.
    /// </summary>
    /// <param name="advancedBefore">The app showed its Advanced view when setup opened.</param>
    public void SetupClosed(bool finished, bool advanced, bool advancedBefore)
    {
        if (!finished) return;
        rememberView(advanced);
        startUpdates();
        if (advanced != advancedBefore) switchView(advanced);
        ShowWindow();
    }
}

/// <summary>
/// What the tray shows of the token-leak guard while this sign-in is not protected (<paramref name="notProtected"/>: the
/// guard's <see cref="TokenLeakGuard.NotProtectedNow"/>): the amber dot (over green; red stays red), <see cref="Line"/> in
/// the icon's tooltip and at the top of its menu, and a click on that line or on the icon turns the workaround on
/// (<paramref name="turnOn"/>: the guard's <see cref="TokenLeakGuard.TurnOnFromTray"/>, which tries at once, since the
/// click is the user's on PoolWatch, and asks for its one click only if Windows still refuses). Once it is on again, the
/// dot and the line go: at the next refresh of the icon, which a click asks for (<paramref name="refresh"/>) once its
/// turn-on is done. The guard opens no window for this later in a sign-in; the tray is where it is shown.
/// </summary>
internal sealed class GuardTray(Func<bool> notProtected, Func<Task<bool>> turnOn, Action refresh)
{
    /// <summary>The line in the tooltip and at the top of the menu.</summary>
    public const string Line = "Token-leak guard: not protected right now. Click to turn it on.";

    /// <summary>The most a tray icon's tooltip shows (NotifyIcon.Text).</summary>
    public const int MaxTooltip = 127;

    private int _busy;

    /// <summary>Whether the guard says this sign-in is not protected now (one read of its setting).</summary>
    public bool NotProtected => notProtected();

    /// <summary>The icon's state: the pool's (<paramref name="pool"/>), and amber over green while the guard is not protected.</summary>
    public static TrayState State(TrayState pool, bool guardNotProtected) => guardNotProtected && pool == TrayState.Green ? TrayState.Amber : pool;

    /// <summary>
    /// The tooltip: <paramref name="totals"/>, then <see cref="Line"/> while the guard is not protected, then an
    /// experiment's status; cut at <see cref="MaxTooltip"/>, so the guard's line, before the experiment's, is the last to go.
    /// </summary>
    public static string Tooltip(string totals, bool guardNotProtected, string? experiment)
    {
        string text = totals + (guardNotProtected ? "\n" + Line : "") + (experiment is null ? "" : "\n" + experiment);
        return text.Length > MaxTooltip ? text[..MaxTooltip] : text;
    }

    /// <summary>
    /// A click on the icon or on the line: while the guard is not protected, turns it on (one at a time: a click while one
    /// is under way does nothing), then refreshes the icon; nothing otherwise. Never throws.
    /// </summary>
    public async Task Clicked()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            if (!notProtected()) return;
            await turnOn();
        }
        catch { /* the guard logs its own failures */ }
        finally
        {
            Volatile.Write(ref _busy, 0);
            try { refresh(); } catch { }
        }
    }
}

/// <summary>
/// What a click on one of the tray's notices does. Every click opens something: the place the latest notice offers (Active
/// changes, Memory, or the token-leak guard), once, else the main window (<paramref name="openWindow"/>), which is also what a notice
/// with nothing of its own opens. Windows says only that a notice of this icon was clicked, never which, and it can still
/// send that click after the notice left the screen (from the notification centre), so a close changes nothing: a close
/// that comes late, after the next notice showed, can never take that notice's action away. Each notice shown, each
/// click and the first close after each notice is one line in <paramref name="log"/>.
/// </summary>
internal sealed class BalloonClick(Action openWindow, Action<string> log)
{
    private Action? _action;
    private string _title = "";
    private bool _closeLogged = true;

    /// <summary>A notice titled <paramref name="title"/> is shown, with what a click on it opens (null: the main window).</summary>
    public void Shown(string title, Action? onClick)
    {
        _action = onClick;
        _title = title;
        _closeLogged = false;
        log($"notice shown: {title}");
    }

    /// <summary>A notice was clicked: the latest notice's own place (once), else the main window.</summary>
    public void Clicked()
    {
        var action = _action;
        _action = null; // run once: a later click (an older notice in the notification centre) opens the window
        log(action is null ? $"notice clicked (the latest was \"{_title}\"): the main window opens" : $"notice clicked: \"{_title}\" opens its place");
        (action ?? openWindow)();
    }

    /// <summary>A notice left the screen (timed out into the notification centre, closed, or replaced): its click still counts.</summary>
    public void Closed()
    {
        if (_closeLogged) return;
        _closeLogged = true;
        log($"notice closed (the latest was \"{_title}\")");
    }
}

/// <summary>
/// PoolWatch's own memory once one of its windows other than the main one stops showing (About, Report an issue, Active
/// changes, Settings and its Advanced grid, setup and How PoolWatch works, and every other): each time the UI thread goes
/// idle it counts those that show (<paramref name="shown"/>), and when fewer show than at its last look, one has closed or
/// hidden, so it asks for what the main window asks for when it hides (<paramref name="release"/>: the engine's
/// ReleaseMemory, after which the next sample compacts the heap and empties the working set; that request has no guard,
/// and several before one sample run it once). Building a window touches pages that stay in the working set after it has
/// gone: in a probe, 10 windows built, shown and closed added 38 MB of working set, 27 MB of it private and 11 MB shared
/// (private memory grew 20 MB); in three CI UI soaks, the 8 windows (16 screenshots) the end-of-run walk made in about
/// 4 s, with no trim between them, took the working set from a steady peak of 86 to 96 MB to 127 to 131 MB, which the About drawn last in that walk
/// read as over budget. WinForms raises no event when any of a thread's windows closes, so one look at its idle covers
/// every window, a modal one and one added later too, and costs a count of the open windows.
/// </summary>
internal sealed class OtherWindows(Func<int> shown, Action release)
{
    private int _shown;

    /// <summary>The UI thread is idle: when fewer windows show than at the last look, one closed or hid, and memory is given back.</summary>
    public void Look()
    {
        int now = shown();
        if (now < _shown) release();
        _shown = now;
    }

    /// <summary>
    /// How many of <paramref name="open"/> (Application.OpenForms: the windows shown at least once and not closed since)
    /// show, other than <paramref name="main"/> (null before it is made).
    /// </summary>
    public static int Shown(FormCollection open, Form? main)
    {
        int count = 0;
        for (int i = 0; i < open.Count; i++) // by index: a look at every idle allocates nothing
            if (Counts(open[i], main)) count++;
        return count;
    }

    /// <summary>Whether <paramref name="form"/> counts: it shows, and it is not the main window.</summary>
    internal static bool Counts(Form? form, Form? main) => form is { Visible: true } && form != main;
}

/// <summary>
/// Settings, one at a time, from either main view, the tray menu or the token-leak notice in the Advanced view.
/// Asked for while it is open (the tray menu still opens while it shows), the one open is brought to the front
/// (<paramref name="bring"/>) and no second one is made. Each opening makes a new one (<paramref name="make"/>, so it
/// starts from what is saved, with the settings in effect now) and shows it as a dialog (<paramref name="show"/>, which
/// returns once it closes); it is disposed then, also when showing it threw.
/// </summary>
internal sealed class SettingsWindow(Func<Form> make, Action<Form> show, Action<Form> bring)
{
    private Form? _open;

    /// <summary>The Settings window open now; null when none is.</summary>
    public Form? Open => _open is { IsDisposed: false } f ? f : null;

    /// <summary>Opens Settings and returns once it closes; brings the one open to the front instead when there is one.</summary>
    public void Show()
    {
        if (Open is { } open)
        {
            bring(open);
            return;
        }
        var form = make();
        _open = form;
        try { show(form); }
        finally
        {
            _open = null;
            form.Dispose();
        }
    }
}

/// <summary>
/// CI's UI run, after it clicked the tray menu's Settings... (<see cref="TrayApp.SettingsFromTrayForTest"/>): what each tick
/// of its wait does, and what it found. Once the Settings window shows (<paramref name="settings"/>,
/// <paramref name="shows"/>), it is read and closed: its title, whether it has a taskbar button, whether it sits centred on
/// its screen (<see cref="Centred"/>, from where it really is) and whether the main window shows
/// (<paramref name="mainShown"/>). When none shows within <see cref="MaxTicks"/> ticks, every window the click opened
/// (<paramref name="openedSince"/>) is closed, so the click returns, and the result says why nothing opened; so does a
/// failure of the click's action (<see cref="Failed"/>, told in place of its box). Without a window of its own: the tray
/// app passes what each of those reads, and the tests pass forms they never show.
/// </summary>
internal sealed class TraySettingsCheck(Func<Form?> settings, Func<Form, bool> shows, Func<IReadOnlyList<Form>> openedSince, Func<bool> mainShown)
{
    /// <summary>A tick of the wait, in milliseconds.</summary>
    public const int TickMs = 100;
    /// <summary>The wait gives up after this many ticks without a Settings window that shows: 10 s.</summary>
    public const int MaxTicks = 100;

    private int _ticks;
    private string? _title, _error;
    private bool _taskbar, _centred, _mainShown;

    /// <summary>
    /// Whether a window with these bounds is where a window centred on a screen with this working area is: in its middle,
    /// or at its left or top edge along a side the window is longer than the area on (where WinForms puts one it centres),
    /// within 2 pixels. A window left where Windows puts a new one by default (near the top left), or at the middle of
    /// another screen, is not.
    /// </summary>
    public static bool Centred(Rectangle window, Rectangle area) =>
        Math.Abs(window.X - Math.Max(area.X, area.X + (area.Width - window.Width) / 2)) <= 2 &&
        Math.Abs(window.Y - Math.Max(area.Y, area.Y + (area.Height - window.Height) / 2)) <= 2;

    /// <summary>One tick of the wait; true once it is over: the window was read and closed, or none showed in time and what the click opened was closed.</summary>
    public bool Tick()
    {
        if (settings() is { } form && shows(form))
        {
            (_title, _taskbar, _centred, _mainShown) = (form.Text, form.ShowInTaskbar, Centred(form.Bounds, Screen.FromControl(form).WorkingArea), mainShown());
            form.Close();
            return true;
        }
        if (++_ticks < MaxTicks) return false;
        _error ??= $"no Settings window showed within {MaxTicks * TickMs / 1000} s";
        foreach (var opened in openedSince()) opened.Close();
        return true;
    }

    /// <summary>The click's action failed: its message, in place of the box it would have shown (the first one is kept).</summary>
    public void Failed(string message) => _error ??= message;

    /// <summary>What the run writes to smoke.json: opened only when a Settings window showed and nothing failed; else why not (error).</summary>
    public object Result(bool simpleView) => new
    {
        opened = _title is not null && _error is null, title = _title, showInTaskbar = _taskbar, centredOnScreen = _centred, mainWindowShown = _mainShown, simpleView,
        error = _error ?? (_title is null ? "the click returned before a Settings window showed" : null),
    };
}
