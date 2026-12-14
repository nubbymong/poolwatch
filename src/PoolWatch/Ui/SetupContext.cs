using PoolWatch.Analysis;
using PoolWatch.Core.Cache;
using PoolWatch.Core.Changes;
using PoolWatch.Core.Knowledge;
using PoolWatch.Core.Recommendations;
using PoolWatch.Core.Setup;
using PoolWatch.Core.TokenGuard;
using PoolWatch.Engine;
using PoolWatch.Engine.Changes;
using PoolWatch.Engine.Setup;
using PoolWatch.Native;

namespace PoolWatch.Ui;

/// <summary>What the setup guide and the suggestions ask of the app around them (the tray app implements it).</summary>
internal interface IShell
{
    /// <summary>Shows the main window in Advanced view on a tab: 0 Pool causes, 1 Services, 2 Tasks and startup apps.</summary>
    void ShowAdvanced(int tab);
    void ShowMemoryWatch() { }
    void ShowStorageWatch() { }
    /// <summary>Opens the AppData links window (the tray app's; a shell without it, as the tests' are, does nothing).</summary>
    void ShowAppDataLinks() { }
    void ShowActiveChanges();
    /// <summary>Opens Report an issue, with that incident's summary offered when a folder is given.</summary>
    void ShowReport(string? incidentDir);
    /// <summary>
    /// Opens Settings, one at a time (the tray menu's Settings... in either view, and the Advanced view's Settings button):
    /// asked for while it is open, the one open comes to the front.
    /// </summary>
    void ShowSettings();
    /// <summary>
    /// Runs the token-leak guard's sign-in check now, with its notices (shown only when the guard needs the user's click):
    /// true when this sign-in is protected or needs no protection, false when it could not be protected yet (its notice
    /// says what to do).
    /// </summary>
    Task<bool> StartTokenGuard();
}

/// <summary>The update notice's switch, as the setup guide shows it; the app binds it to its setting, applied at once.</summary>
internal interface IUpdateCheck
{
    bool Enabled { get; set; }
}

/// <summary>
/// Everything the setup guide and the Simple view's suggestions need, made once by the tray app: the PC's facts (scanned
/// on demand), the hidden suggestions and the guide's completion (setup.json), and the actions behind the buttons.
/// </summary>
internal sealed class SetupContext
{
    private readonly Lazy<bool> _launcherInstalled = new(() => ChatGptShortcut.Launcher() is not null);

    /// <param name="smoke">The CI UI test: every button refuses, and the guide does not start the token-leak check.</param>
    /// <param name="updates">The update notice's switch; null leaves its row out of the guide.</param>
    public SetupContext(MonitorEngine engine, AnalysisPipeline analysis, UiActions actions, LiveSettings live, ChangeLedger ledger, IShell shell, bool smoke,
        IUpdateCheck? updates = null)
    {
        Engine = engine;
        Analysis = analysis;
        Actions = actions;
        Live = live;
        Ledger = ledger;
        Shell = shell;
        Smoke = smoke;
        Updates = updates;
        Knowledge = new KnowledgeUpdates(engine.Paths);
        Probe = new EnvironmentProbe(engine, analysis);
        Store = new RecommendationStore(engine.Paths, engine.Log);
        Recommendations = new RecommendationActions(new WindowsSetupSystem(this), live, shell, Store, smoke);
        var links = new WindowsLinkSystem();
        LinkFixes = new AppDataLinkFixes(links, ledger.Records, engine.Log);
        AppDataLinks = new AppDataLinkWatch(() => AppDataLinkFinder.Scan(links, engine.Log.Info), engine.Log);
    }

    public MonitorEngine Engine { get; }
    public AnalysisPipeline Analysis { get; }
    public UiActions Actions { get; }
    public LiveSettings Live { get; }
    public ChangeLedger Ledger { get; }
    public IShell Shell { get; }
    public bool Smoke { get; }
    public IUpdateCheck? Updates { get; }
    public KnowledgeUpdates Knowledge { get; }
    internal UpdateCheck? DailyUpdates { get; set; }
    public EnvironmentProbe Probe { get; }
    public RecommendationStore Store { get; }
    public RecommendationActions Recommendations { get; }
    /// <summary>The last look for links under AppData that leak inside the Claude and Codex apps, and the look itself.</summary>
    public AppDataLinkWatch AppDataLinks { get; }
    /// <summary>The AppData links window's changes (recorded for Active changes).</summary>
    public AppDataLinkFixes LinkFixes { get; }

    /// <summary>The installer put the ChatGPT shortcut's launcher next to PoolWatch (read once).</summary>
    public bool LauncherInstalled => _launcherInstalled.Value;

    /// <summary>
    /// Settings for one opening (the caller disposes it), with the offer to make the Codex shortcut again when the ChatGPT
    /// desktop app is installed, the launcher is there and the shortcut is not on the desktop. Its Save records a changed
    /// record mode or cleanup as the owner's choice of what PoolWatch keeps on disk (setup.json, <see cref="Store"/>).
    /// </summary>
    public SettingsDialog NewSettings()
    {
        bool onDesktop = ShortcutOffer.OnDesktop(() => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), File.Exists);
        var offer = ShortcutOffer.Offered(Probe.Last?.ChatGptInstalled == true, ChatGptShortcut.Launcher() is not null, onDesktop)
            ? new ShortcutOffer(() => Recommendations.CreateCodexShortcut("Settings"))
            : null;
        return new(Engine, Analysis, Actions, Live, Shell, offer, Store, DailyUpdates);
    }

    /// <summary>
    /// The rules' inputs, from memory and the cached facts (nothing is scanned for them): cheap enough for a once-a-minute
    /// refresh. The links under AppData are the last look's; a look older than an hour starts again in the background
    /// (<see cref="AppDataLinkWatch.ScanIfOld"/>, never in the CI UI test), and its result is in the next refresh.
    /// </summary>
    public RecommendationInputs Inputs()
    {
        if (!Smoke) AppDataLinks.ScanIfOld();
        return RecommendationInputsBuilder.Build(Engine, Analysis, Probe.Last, Store, Ledger.Records.Has(RecordKind.Shortcut),
            LauncherInstalled, Recommendations.LeakTestNow, Core.Model.Moment.Now()) with
        {
            AppDataLinksToFix = AppDataLinks.Last?.ToAct ?? 0,
            AppDataLinksFixed = Ledger.Records.Has(RecordKind.PathEntry) || Ledger.Records.Has(RecordKind.EnvironmentVariable) ||
                                Ledger.Records.Has(RecordKind.RemovedPathEntry),
        };
    }

    /// <summary>Whether clearing the cache frees kernel pool on this PC, from the clears so far.</summary>
    public ClearEvidence ClearEvidence() => Analysis.Diagnostics.Cache.Evidence();

    /// <summary>
    /// The Simple view's cards (<see cref="Suggest"/>), with the known issues matched against what PoolWatch holds now
    /// (memory and the cached facts: nothing is scanned), cheap enough for the once-a-minute refresh.
    /// </summary>
    public IReadOnlyList<Recommendation> Suggestions() => SuggestionsAndKnownIssues().Suggestions;

    /// <summary>
    /// The Simple view's cards and the known issues they were matched with: Pool causes shows each match's note, which
    /// points at the card for its action while that card is offered.
    /// </summary>
    public (IReadOnlyList<Recommendation> Suggestions, IReadOnlyList<KnownIssueMatch> KnownIssues) SuggestionsAndKnownIssues()
    {
        var knowledge = Smoke ? KnowledgeBase.Embedded() : Knowledge.MemoryKnowledge();
        var inputs = Inputs();
        var matches = KnownIssueMatcher.Match(knowledge, KnownIssueEvidence(inputs, knowledge));
        return (Suggest(inputs, matches, Probe.Last, ClearEvidence()), matches);
    }

    /// <summary>
    /// Up to 3 offers. An offer that a known issue on this PC explains gives that issue's reason
    /// (<see cref="KnownIssueMatcher.Explain"/>); the hourly clear shows only where it applies, and once a clear helped here,
    /// what it freed is its reason (<see cref="ClearAdvice"/>).
    /// </summary>
    internal static IReadOnlyList<Recommendation> Suggest(RecommendationInputs inputs, IReadOnlyList<KnownIssueMatch> matches, EnvironmentFacts? facts,
        ClearEvidence evidence) =>
        ClearAdvice.ForSimpleView(KnownIssueMatcher.Explain(RecommendationRules.Current(inputs, max: 4), matches), facts, evidence,
            fileRecordsGrew: inputs.FileSystemMetadataGrewLast24h);

    /// <summary>
    /// What the known issues are matched against: the clears, the running programs and the Windows setting that stops the
    /// token leak are read first, then the history under its lock.
    /// </summary>
    private KnowledgeEvidence KnownIssueEvidence(RecommendationInputs inputs, KnowledgeBase knowledge)
    {
        var clears = Analysis.Diagnostics.Cache.History();
        var running = Engine.Registry.LiveRecords();
        uint? foregroundLockTimeout = TokenGuardNative.GetForegroundLockTimeout();
        lock (Analysis.History.SyncRoot)
            return KnowledgeEvidence.Gather(knowledge, Analysis.History, clears, CacheClearer.MeasureAfter, inputs, foregroundLockTimeout, running);
    }
}

/// <summary>The real PC behind <see cref="RecommendationActions"/>.</summary>
internal sealed class WindowsSetupSystem(SetupContext c) : ISetupSystem
{
    private CacheClearer Cache => c.Analysis.Diagnostics.Cache;

    public EnvironmentFacts? Facts => c.Probe.Last;
    /// <summary>The PC read again after a change: given up on once the scan has run for a minute, as every scan is by default (the facts from before stay).</summary>
    public Task<EnvironmentFacts> Rescan() => c.Probe.ScanAsync();
    public bool Elevated => CacheHelper.IsElevated;
    public bool OwnClearTask => Cache.HelperStatus?.LegacyTaskPresent ?? c.Probe.Last?.OwnClearTasks.Count > 0;
    public void RefreshClearStatus() => Cache.RefreshStatus();
    public string? RegisterLogonTask() => new WindowsLogonTasks(c.Engine.Paths).RegisterCurrent();
    public (IReadOnlyList<CacheHelper.LegacyTaskInfo> Removed, string? Error) ReplaceClearTasks(LiveSettings live, string via, ReplacementClear? shown = null) =>
        ClearTaskReplacer.Replace(c.Ledger.Records, live, via, shown);
    public Task<LeakVerdict?> CheckTokenLeak(CancellationToken stop) => c.Analysis.Diagnostics.Guard.TestOnly(stop);
    public (bool Ok, string Message) CreateChatGptShortcut(string? iconPath, string via) => ChatGptShortcut.Create(c.Engine.Paths, c.Ledger.Records, iconPath, via);
    public string IncidentsDir => c.Engine.Paths.IncidentsDir;
    public void Timeline(string line) => c.Analysis.Diagnostics.RecordOwnerChange(line, null);
}
