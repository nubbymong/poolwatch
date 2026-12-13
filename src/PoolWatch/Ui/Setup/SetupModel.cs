using System.Globalization;
using PoolWatch.Core;
using PoolWatch.Core.Impact;
using PoolWatch.Core.Setup;
using PoolWatch.Core.TokenGuard;

namespace PoolWatch.Ui.Setup;

/// <summary>The eight steps of the first-run setup, numbered as the rail shows them.</summary>
internal enum SetupStep { Welcome = 1, YourPc, Safety, StandbyCache, Fixes, Services, Records, Ready }

/// <summary>When PoolWatch empties the standby cache: the four choices of the Standby cache step.</summary>
internal enum CacheChoice { Schedule, PoolSize, Either, Later }

/// <summary>A known cause of a growing kernel pool, one row of "How your PC is impacted".</summary>
internal enum Cause { DevDriveRecords, Defender, CodexShaderCache, BackgroundServices, TokenLeak }

/// <summary>Where this session's look for the Windows token leak stands.</summary>
internal enum LeakState
{
    /// <summary>The check runs now (usually about 20 seconds).</summary>
    Checking,
    Found,
    /// <summary>The check found none on this build, or this build is older than the ones that have it.</summary>
    NotFound,
    NotAffected,
    Unclear,
    /// <summary>Something on the PC already works around it, so the check cannot measure it.</summary>
    WorkedAround,
    /// <summary>The check could not run, or PoolWatch could not tell.</summary>
    NotChecked,
    /// <summary>The token-leak guard is on: the leak cannot build up.</summary>
    GuardOn,
}

/// <summary>
/// The words of the first-run setup, from the approved design (first run, version 6), with the changes agreed after it:
/// no restore point, no tour button, and the token-leak guard's own words wherever it is offered; and the Records step's,
/// from its approved design (records step, version 2), with one agreed change: the Reports only card's last line is "No
/// all-day record is kept." (the approved "Nothing is written until the pool grows." was not true: the log and settings are
/// still written, and so are reports with no growth behind them, the boot report and the crash and restart reports).
/// </summary>
internal static class SetupText
{
    public const string WindowTitle = "Set up AI Dev Companion";
    public const string Brand = "AI Dev Companion";
    public const string HowItWorks = "How AI Dev Companion works";
    public const string Next = "Next", Back = "Back", Working = "Working...";
    /// <summary>The Records step's button when it opens alone, after an upgrade (<see cref="SetupFlow.RecordsOnly"/>).</summary>
    public const string Done = "Done";
    /// <summary>Under a change that did not work, when Next stays on the step.</summary>
    public const string NextAgain = "Press Next again to go on without it.";
    /// <summary>The same, on the Records step alone, whose button is Done.</summary>
    public const string DoneAgain = "Press Done again to go on without it.";
    /// <summary>The question when the owner closes setup on its first run (Yes closes it).</summary>
    public const string CloseFirstRun =
        "Close setup?\n\nAI Dev Companion keeps watching the kernel pool from the tray. Changes you already made with Next stay. " +
        "Setup opens again the next time you open or restart the app.";

    // 1 Welcome
    public const string WelcomeTitle = "Welcome to AI Dev Companion";
    public const string Mission = "Keeps your Windows 11 PC fast and stable through long days of agentic coding.";
    public static readonly IReadOnlyList<(SetupIcon Icon, string Title, string Text)> Pillars =
    [
        (SetupIcon.Pool, "Watches the kernel pool", "Shows what is making it grow, in plain words."),
        (SetupIcon.Sweep, "Stops the build-up", "Empties the standby cache before the pool slows you down."),
        (SetupIcon.Wrench, "Fixes known issues", "The token leak, Codex's shader cache, Defender on Dev Drives."),
        (SetupIcon.Layers, "Trims background work", "If you want: services, scheduled tasks and startup apps you don't need."),
    ];
    // The level picks only the view the app opens in (SetupSession.Advanced): setup's eight steps and their choices are the
    // same either way, so the words claim nothing for setup ("Setup picks safe settings for you" and "Setup shows every
    // choice" were not true).
    public const string LevelQuestion = "Choose how the app opens";
    public const string Simple = "Simple", Advanced = "Advanced", Recommended = "Recommended";
    public const string SimpleText = "The app opens on the essentials: the kernel pool, its trend and what to do about it.";
    public const string AdvancedText = "The app opens with every number and tool: Pool causes, services, tasks and startup apps.";
    public const string LevelLater = "Setup is the same either way. You can switch views later in the app.";
    public const string Duration = "Setup takes about 3 minutes";
    public const string GetStarted = "Get started";

    // 2 Your PC
    public const string ImpactTitle = "How your PC is impacted";
    public const string ImpactLead = "AI Dev Companion checked this PC for the known causes of a growing kernel pool.";
    public const string Looking = "Looking at your PC...";
    /// <summary>Under a step whose Next waits for the scan (its choices depend on what it finds).</summary>
    public const string WaitForScan = "Looking at your PC... Next is ready in a moment.";
    public const string NotRead = "AI Dev Companion could not read this PC's details. It keeps watching, and suggests fixes in the app.";
    public const string StillWatching = "Still watching";
    public const string CheckingNow = "Checking...";
    /// <summary>The level word of a cause PoolWatch could not tell about (a check that could not run or was unclear, or a value it could not read).</summary>
    public const string NotKnown = "Not known";

    // 3 Safety
    public const string SafetyTitle = "You stay in control";
    public static readonly IReadOnlyList<string> Promises =
    [
        "Nothing changes without your OK.",
        "Anything AI Dev Companion changes can be put back, one at a time or all at once.",
        "Uninstalling puts each change back, or says why it could not.",
    ];

    // 4 Standby cache
    public const string CacheTitle = "When should AI Dev Companion empty the standby cache?";
    public const string CacheLead = "Spare copies of files already saved on disk. Emptying it also frees the kernel pool records kept for them. Nothing is lost.";
    public const string ChartLegend = "Kernel pool (paged + non-paged)";
    public const string Schedule = "On a schedule", PoolSize = "At a pool size", Either = "Whichever comes first", Later = "Decide later";
    public const string Every = "Every", WhenItReaches = "When it reaches", Or = "or";
    public const string LaterText = "AI Dev Companion watches the pool and suggests when.";
    /// <summary>What a clear is like while it runs, said where clearing is turned on.</summary>
    public const string Stutter = "Video or the mouse may stutter for a few seconds while it empties.";
    /// <summary>
    /// The urgent clear's switch, under the choices that clear (<see cref="Settings.AutoClearUrgent"/>): a clear at once
    /// (the full one, or the light one in "lowpriority" mode) while the non-paged pool is over its alert and still rising,
    /// between the rule's own clears. Its name, as Settings' box says it too.
    /// </summary>
    public const string UrgentTitle = "Clear at once if the non-paged pool is over its limit and still rising";

    /// <summary>The switch's row on the step, with the limit as set: "Also clear at once if the non-paged pool is over 5 GB and still rising".</summary>
    public static string UrgentRow(long alertBytes) => $"Also clear at once if the non-paged pool is over {Gb(alertBytes / (double)(1L << 30))} and still rising";

    /// <summary>With a RAMMap clear task of your own: a rule here replaces it, so the two never both run.</summary>
    public const string ReplacesOwnTask =
        "A task of your own clears the cache with RAMMap. Choosing a rule here replaces it, so the two never both run; your task is saved, so you can put it back.";

    // 5 Fixes
    public const string FixesTitle = "Fixes for this PC";
    public const string Why = "Why?";
    public const string On = "On", Off = "Off", Yes = "Yes", No = "No";
    public const string ShowMeHow = "Show me how";

    // 6 Services
    public const string LaterTag = "For later, in the app";
    public const string ServicesTitle = "Trim background services, when you're ready";
    public const string ServicesLead = "Setup doesn't change any services. Some run all day without you needing them, and AI Dev Companion can help you trim them later.";
    public const string WindowsServices = "Windows services", KnowsThese = "AI Dev Companion knows these";
    public const string WindowsServicesText = "It tells you what each one does and what you'd lose, so you can turn off the ones you don't need.";
    public const string OtherServices = "Services from other apps", WithYourAgent = "Decide with your AI agent";
    public static readonly IReadOnlyList<string> AgentSteps = ["AI Dev Companion gives you a prompt", "Your agent asks how you use your apps", "AI Dev Companion imports its answer"];
    public const string PutBack = "Anything you turn off can be put back, one at a time or all at once.";
    public const string FindIt = "Find it in AI Dev Companion under Services.";

    // 7 Records
    public const string RecordsTitle = "What should AI Dev Companion keep on disk?";
    public const string RecordsLead = "AI Dev Companion watches the kernel pool live and tells you when it grows, whichever you choose. This decides what it writes down.";
    public const string ReportsOnly = "Reports only", Detailed = "Detailed recording";
    public const string ReportsWhat = "A report each time the pool grows: what grew, the programs behind it, and a draft bug report for whoever makes the cause.";
    public const string ReportsWhy = "Enough to find a leak and report it. Most people need nothing more.";
    /// <summary>
    /// The owner's truth fix (2026-11-10) of the approved "Nothing is written until the pool grows." and of the first fix,
    /// "Nothing is recorded until the pool grows.": the boot report and the crash and restart reports are written without
    /// any growth; what Reports only leaves out is the day's record (data\&lt;yyyyMMdd&gt;\).
    /// </summary>
    public const string ReportsCost = "No all-day record is kept.";
    public const string DetailedWhat = "The reports, plus a record of everything AI Dev Companion watches, all day: the pool and its memory tags, programs and their handles, services, and every program started.";
    public const string DetailedWhy = "Useful when a leak builds up slowly over days, to compare a good day with a bad one, or when a developer asks for more than a report.";
    public const string DetailedCost = "Up to about 60 MB a day on a PC doing heavy agentic coding.";
    public const string CleanUpAfter = "Clean up reports and records after";
    public const string ChangeLater = "You can change both later in Settings.";
    public const string StayLocal = "Both stay on this PC and are never sent. They hold full command lines, which can contain passwords, so look before you share one.";

    // 8 Ready
    public const string ReadyTitle = "AI Dev Companion is watching";
    public const string ReadyLead = "You can change any of this later.";
    public const string TrayNote = "AI Dev Companion lives here, next to the clock.";
    public const string OpenApp = "Open AI Dev Companion";

    /// <summary>The rail's name for a step.</summary>
    public static string Rail(SetupStep step) => step switch
    {
        SetupStep.Welcome => "Welcome",
        SetupStep.YourPc => "Your PC",
        SetupStep.Safety => "Safety",
        SetupStep.StandbyCache => "Standby cache",
        SetupStep.Fixes => "Fixes",
        SetupStep.Services => "Services",
        SetupStep.Records => "Records",
        _ => "Ready",
    };

    /// <summary>"1 day", "7 days".</summary>
    public static string Days(int days) => days == 1 ? "1 day" : $"{days.ToString(CultureInfo.CurrentCulture)} days";

    /// <summary>"Fix in step 4": where setup fixes a cause, never "Fixed" (nothing is fixed until that step).</summary>
    public static string FixIn(SetupStep step) => $"Fix in step {(int)step}";
    public const string TrimInApp = "Trim in the app";

    /// <summary>"High impact", "Medium impact", "Low impact", "None".</summary>
    public static string Level(ImpactLevel level) => level == ImpactLevel.None ? "None" : $"{level} impact";

    /// <summary>"1 hour", "2 hours", "1.5 hours".</summary>
    public static string Hours(double hours) => hours == 1 ? "1 hour" : $"{Number(hours)} hours";

    /// <summary>"8 GB".</summary>
    public static string Gb(double gb) => $"{Number(gb)} GB";

    public static string Number(double n) => n.ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>"D:", "D: and E:", "D:, E: and F:".</summary>
    public static string Drives(IReadOnlyList<string> roots)
    {
        var letters = roots.Select(EnvironmentFacts.Letter).ToList();
        return letters.Count <= 1 ? string.Concat(letters) : string.Join(", ", letters.Take(letters.Count - 1)) + " and " + letters[^1];
    }
}

/// <summary>
/// Which step setup is on and whether its window may close without asking. The first run cannot be skipped: it completes
/// only on the Ready step's button; a close the owner asks for asks first (PoolWatch exiting, or Windows shutting down,
/// closes it without asking), and the next way into the window, or the next start, opens setup again. Opened again later
/// from the tray, it can be cancelled. <paramref name="recordsOnly"/>: the Records step alone, as it opens by itself after
/// an upgrade from a version without it (<see cref="RecordsOnly"/>).
/// </summary>
internal sealed class SetupFlow(bool firstRun, bool recordsOnly = false)
{
    /// <summary>Every step of setup, in order.</summary>
    public static readonly IReadOnlyList<SetupStep> Steps = Enum.GetValues<SetupStep>();

    public bool FirstRun { get; } = firstRun && !recordsOnly;
    /// <summary>
    /// The Records step alone (after an upgrade from 1.0.0-beta.2, which had none): the rail lists only it, it has no Back,
    /// its button is Done (which finishes), and closing it without Done cancels it at once (it opens again at the next start).
    /// </summary>
    public bool RecordsOnly { get; } = recordsOnly;
    /// <summary>The steps this setup shows, in order: every step, or the Records step alone.</summary>
    public IReadOnlyList<SetupStep> Shown { get; } = recordsOnly ? [SetupStep.Records] : Steps;
    public SetupStep Step { get; private set; } = recordsOnly ? SetupStep.Records : SetupStep.Welcome;
    /// <summary>The last step's button was pressed (Ready's, or the Records step's alone): setup is complete.</summary>
    public bool Finished { get; private set; }

    /// <summary>The last step this setup shows: Ready, or the Records step alone.</summary>
    public SetupStep Last => Shown[^1];

    /// <summary>Where <paramref name="step"/> is in this setup, from 1 (the rail's number, and "Step 7 of 8").</summary>
    public int Number(SetupStep step)
    {
        for (int i = 0; i < Shown.Count; i++) if (Shown[i] == step) return i + 1;
        return 0;
    }

    public bool CanGoBack => Step != Shown[0] && !Finished;

    /// <summary>The next step; false on the last one.</summary>
    public bool Forward()
    {
        if (Step == Last || Finished) return false;
        Step++;
        return true;
    }

    public bool Back()
    {
        if (!CanGoBack) return false;
        Step--;
        return true;
    }

    /// <summary>Straight to a step this setup shows, without applying anything on the way (the CI UI test's screenshots).</summary>
    public void GoTo(SetupStep step)
    {
        if (Number(step) > 0) Step = step;
    }

    public void Finish() => Finished = true;

    /// <summary>
    /// Whether the window may close for <paramref name="reason"/> without asking: always once setup is finished or when it
    /// is not the first run (a re-run is cancelled by closing it); on the first run only when PoolWatch or Windows closes
    /// it. A close the owner asks for on the first run asks first (<c>SetupWizardForm.OnFormClosing</c>).
    /// </summary>
    public bool MayClose(CloseReason reason) => Finished || !FirstRun || reason is not (CloseReason.UserClosing or CloseReason.None);

    /// <summary>How the rail marks <paramref name="step"/>: done, the one shown, or still to come.</summary>
    public RailMark Mark(SetupStep step) => step < Step || Finished ? RailMark.Done : step == Step ? RailMark.Now : RailMark.Ahead;
}

/// <summary>
/// The Records step's two choices and the cleanup's days: what PoolWatch keeps on disk (<see cref="Settings.RecordMode"/>)
/// and after how many days of the PC's awake time reports, records and exports are cleaned up
/// (<see cref="Settings.RetentionDays"/>, one setting for them all). Pure.
/// </summary>
internal static class RecordChoices
{
    /// <summary>The days the select offers (with the current value too when it is none of them, <see cref="DayOptions"/>).</summary>
    public static readonly IReadOnlyList<int> Days = [1, 3, 7, 14, 30, 60, 90];

    /// <summary>The recommended choice, marked so on the step and chosen on a first run: Reports only.</summary>
    public const RecordMode Recommended = RecordMode.ReportsOnly;

    /// <summary>The days the select offers: <see cref="Days"/>, with <paramref name="current"/> in order among them when it is a value of its own (set in Settings).</summary>
    public static IReadOnlyList<int> DayOptions(int current) =>
        current > 0 && !Days.Contains(current) ? Days.Append(current).Order().ToList() : Days;

    /// <summary>A mode in the step's words: "Reports only", "Detailed recording".</summary>
    public static string Words(RecordMode mode) => mode == RecordMode.Detailed ? SetupText.Detailed : SetupText.ReportsOnly;

    /// <summary>The Ready step's line: "Reports only, cleaned up after 7 days", "Detailed recording, cleaned up after 1 day".</summary>
    public static string Summary(Settings s) => $"{Words(s.RecordMode)}, cleaned up after {SetupText.Days(s.RetentionDays)}";

    /// <summary>The settings already hold the choice.</summary>
    public static bool InEffect(Settings s, RecordMode mode, int days) => s.RecordMode == mode && s.RetentionDays == days;
}

internal enum RailMark { Done, Now, Ahead }

/// <summary>One row of "How your PC is impacted": the cause, what PoolWatch found, its level and where setup fixes it.</summary>
/// <param name="Level">Null while the token-leak check runs, and when PoolWatch could not tell (<paramref name="NotKnown"/>).</param>
/// <param name="Under">
/// The line under the level: "Fix in step 4", "Trim in the app", "Still watching" (at None and at Not known), or none while
/// the check runs.
/// </param>
/// <param name="FixStep">The step that fixes it, when setup does (never at None or Not known).</param>
/// <param name="NotKnown">
/// PoolWatch could not tell: its check could not run or gave no clear answer, or a value the rule needs could not be read.
/// The row reads "Not known", in grey with an empty meter, never None (which is only for what was read and found clean).
/// </param>
internal sealed record ImpactRow(Cause Cause, SetupIcon Icon, string Title, string Detail, ImpactLevel? Level, string? Under, SetupStep? FixStep, bool NotKnown);

/// <summary>
/// The scan of the PC as "How your PC is impacted" shows it: one row per known cause, its level from
/// <see cref="ImpactRules.FromFacts"/> (a true first run has nothing measured yet), and the step that fixes it. A level
/// of None, and a cause PoolWatch could not tell about (Not known), say PoolWatch is still watching for it. Pure.
/// </summary>
internal static class ImpactRows
{
    /// <summary>Volumes on ReFS: every Dev Drive, and any other drive formatted with ReFS.</summary>
    public static IReadOnlyList<VolumeFact> ReFs(EnvironmentFacts f) =>
        f.Volumes.Where(v => v.IsDevDrive == true || v.FileSystem.Equals("ReFS", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The Dev Drives Defender checks before their files open (the drives the Defender advice is for).</summary>
    public static IReadOnlyList<string> ScannedFirst(EnvironmentFacts f) =>
        f.Volumes.Where(v => v.IsDevDrive == true && ImpactRules.FromFacts.ScannedFirst(f.DefenderPerformanceModeOn, v.Trusted)).Select(v => v.Root).ToList();

    /// <summary>
    /// The Defender row's level; null when what decides it could not be read (the row reads Not known): Defender's settings,
    /// or a volume the scan could not read whole (<see cref="EnvironmentFacts.VolumesNotAllRead"/>), which may be a Dev
    /// Drive, unless the level is one no Dev Drive more could change: None with real-time protection off, or a Dev Drive
    /// found that Defender checks before its files open.
    /// </summary>
    public static ImpactLevel? DefenderLevel(EnvironmentFacts f)
    {
        var devDrives = f.Volumes.Where(v => v.IsDevDrive == true).Select(v => v.Trusted).ToList();
        var level = ImpactRules.FromFacts.DefenderScanning(f.DefenderRealTimeOn, f.DefenderPerformanceModeOn, devDrives.Count == 0 && f.VolumesNotRead ? null : devDrives);
        return f.VolumesNotAllRead && f.DefenderRealTimeOn != false && level != ImpactRules.DefenderDevDriveLevel ? null : level;
    }

    /// <summary>
    /// Why the drives leave a row not known (<see cref="EnvironmentFacts.VolumesNotAllRead"/>): none could be read, or the
    /// ones the scan could not read, and the ReFS ones it could not say are Dev Drives, by letter.
    /// </summary>
    public static string DrivesNotRead(EnvironmentFacts f)
    {
        if (f.VolumesNotRead) return "AI Dev Companion could not read this PC's drives.";
        var said = new List<string>();
        if (f.UnreadVolumes.Count > 0) said.Add($"AI Dev Companion could not read {SetupText.Drives(f.UnreadVolumes)}.");
        var unsure = f.Volumes.Where(v => v.IsDevDrive is null).Select(v => v.Root).ToList();
        if (unsure.Count > 0)
            said.Add($"AI Dev Companion could not read whether {SetupText.Drives(unsure)} {(unsure.Count == 1 ? "is a Dev Drive" : "are Dev Drives")}.");
        return string.Join(" ", said);
    }

    /// <summary>The rows, in the design's order; empty when the PC could not be read. The step lists them <see cref="ByLevel"/>.</summary>
    public static IReadOnlyList<ImpactRow> From(EnvironmentFacts? f, LeakState leak)
    {
        if (f is null) return [];
        return [DevDrive(f), Defender(f), Codex(f), Services(f), TokenLeak(leak)];
    }

    /// <summary>
    /// The rows as the step lists them: by level, the highest first (High, Medium, Low), then the causes PoolWatch could not
    /// tell about (Not known) with a check still running, then None. Rows of the same level keep the design's order.
    /// </summary>
    public static IReadOnlyList<ImpactRow> ByLevel(IEnumerable<ImpactRow> rows) => rows.OrderBy(Rank).ToList(); // OrderBy keeps ties in order

    /// <summary>
    /// Where a row sorts (<see cref="ByLevel"/>): High 0, Medium 1, Low 2, Not known 3, None 4. A row still being checked has
    /// no level yet either, so it sorts with Not known. A level not named here throws rather than sorting with Not known.
    /// </summary>
    public static int Rank(ImpactRow row) => row.Level switch
    {
        ImpactLevel.High => 0,
        ImpactLevel.Medium => 1,
        ImpactLevel.Low => 2,
        null => 3,
        ImpactLevel.None => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(row), row.Level, "No place in the list for this level."),
    };

    /// <param name="level">The rule's level; null when it could not tell, which the row shows as Not known.</param>
    /// <param name="checking">The token-leak check runs now: no level and no line under it yet.</param>
    private static ImpactRow Row(Cause cause, SetupIcon icon, string title, string detail, ImpactLevel? level, SetupStep? fix, string? action = null, bool checking = false) =>
        checking ? new(cause, icon, title, detail, null, null, null, NotKnown: false)
        : level switch
        {
            null => new(cause, icon, title, detail, null, SetupText.StillWatching, null, NotKnown: true),
            ImpactLevel.None => new(cause, icon, title, detail, ImpactLevel.None, SetupText.StillWatching, null, NotKnown: false),
            { } found => new(cause, icon, title, detail, found, fix is { } s ? SetupText.FixIn(s) : action, fix, NotKnown: false),
        };

    private static ImpactRow DevDrive(EnvironmentFacts f)
    {
        var refs = ReFs(f);
        // A ReFS drive found is enough; with none found, a volume the scan could not read whole leaves it not known.
        bool? present = refs.Count > 0 ? true : f.VolumesNotAllRead ? null : false;
        var level = ImpactRules.FromFacts.RefsMetadata(present);
        string detail;
        if (present is null) detail = DrivesNotRead(f);
        else if (refs.Count == 0) detail = "No Dev Drive or ReFS drive on this PC.";
        else
        {
            string drives = SetupText.Drives(refs.Select(v => v.Root).ToList());
            bool one = refs.Count == 1, allDevDrives = refs.All(v => v.IsDevDrive == true);
            detail = allDevDrives
                ? $"{drives} {(one ? "is a Dev Drive" : "are Dev Drives")}, and Windows rarely empties {(one ? "its" : "their")} cache."
                : $"{drives} {(one ? "uses" : "use")} ReFS, and Windows rarely empties {(one ? "its" : "their")} cache.";
        }
        return Row(Cause.DevDriveRecords, SetupIcon.Chip, "Dev Drive records piling up", detail, level, SetupStep.StandbyCache);
    }

    private static ImpactRow Defender(EnvironmentFacts f)
    {
        bool devDrives = f.Volumes.Any(v => v.IsDevDrive == true);
        string title = devDrives ? "Defender scanning your Dev Drives" : "Defender checking your files";
        var level = DefenderLevel(f);
        if (level is null or ImpactLevel.None)
        {
            // Only what was read is said: performance mode covers the Dev Drives only when it is on and each is trusted
            // (None, as with real-time protection off). Settings that could not be read leave the row Not known.
            bool covered = f.DefenderPerformanceModeOn == true && f.Volumes.Where(v => v.IsDevDrive == true).All(v => v.Trusted == true);
            string why = f.DefenderRealTimeOn switch
            {
                false => "Defender's real-time protection is off.",
                null => "AI Dev Companion could not read Defender's settings. Another antivirus may be in use.",
                true when level is null && f.VolumesNotAllRead => DrivesNotRead(f),
                true when covered => "Performance mode covers your Dev Drives.",
                true => "AI Dev Companion could not read whether performance mode covers your Dev Drives.",
            };
            return Row(Cause.Defender, SetupIcon.Shield, title, why, level, null);
        }
        if (!devDrives)
            // Nothing for setup to change: Dev Drive performance mode needs a Dev Drive.
            return Row(Cause.Defender, SetupIcon.Shield, title, "Real-time protection checks each file before it opens. On a Dev Drive it can check them after.", level, null);
        var drives = ScannedFirst(f);
        bool one = drives.Count == 1;
        string detail = f.DefenderPerformanceModeOn == false
            ? $"Performance mode is off for {SetupText.Drives(drives)}."
            : $"{SetupText.Drives(drives)} {(one ? "is" : "are")} not trusted, so performance mode does not cover {(one ? "it" : "them")}.";
        return Row(Cause.Defender, SetupIcon.Shield, title, detail, level, SetupStep.Fixes);
    }

    private static ImpactRow Codex(EnvironmentFacts f)
    {
        bool? installed = f.ChatGptInstalled ? true : f.PackagesNotRead ? null : false;
        string detail = installed switch
        {
            true => "The Codex app is installed.",
            false => "The Codex app is not installed.",
            null => "AI Dev Companion could not read which apps are installed.",
        };
        return Row(Cause.CodexShaderCache, SetupIcon.Chat, "Codex shader cache", detail, ImpactRules.FromFacts.CodexShaderCache(installed), SetupStep.Fixes);
    }

    private static ImpactRow Services(EnvironmentFacts f)
    {
        int? running = f.OptionalServicesRunning > 0 ? f.OptionalServicesRunning : f.ServicesNotRead ? null : 0;
        string detail = running switch
        {
            null => "AI Dev Companion could not read which services are running.",
            > 0 => "Services you may not need, running all day.",
            _ => "None of the services AI Dev Companion knows is running.",
        };
        return Row(Cause.BackgroundServices, SetupIcon.Gear, "Background services", detail, ImpactRules.FromFacts.BackgroundServices(running), null, SetupText.TrimInApp);
    }

    private static ImpactRow TokenLeak(LeakState leak)
    {
        const string watching = "AI Dev Companion keeps watching, and offers the fix if it appears.";
        string detail = leak switch
        {
            LeakState.Checking => "Checking this Windows build for it (usually about 20 seconds)...",
            LeakState.Found => "AI Dev Companion's check found it on this Windows build.",
            LeakState.NotFound => "Not found now. " + watching,
            LeakState.NotAffected => "This Windows build does not have it. " + watching,
            LeakState.Unclear => "The check gave no clear answer. " + watching,
            LeakState.WorkedAround => "Something on this PC already works around it, so AI Dev Companion could not check. " + watching,
            LeakState.GuardOn => "The token-leak guard is on, so it cannot build up.",
            _ => "AI Dev Companion could not check for it now. " + watching,
        };
        // Not known when the check could not run (a workaround already in effect stops it too) or gave no clear answer. A
        // build without the leak or the guard on is None: the leak cannot build up here.
        bool? found = leak switch
        {
            LeakState.Found => true,
            LeakState.NotChecked or LeakState.Unclear or LeakState.WorkedAround => null,
            _ => false,
        };
        return Row(Cause.TokenLeak, SetupIcon.Key, "Windows token leak", detail, ImpactRules.FromFacts.TokenLeak(found), SetupStep.Fixes,
            checking: leak == LeakState.Checking);
    }

    /// <summary>
    /// Where the look for the token leak stands: the guard on; this session's verdict; the check running, or why it could
    /// not run; else what the scan's facts say (a saved verdict for this build, or the live setting).
    /// </summary>
    /// <param name="now">This session's verdict, once a check gave one.</param>
    /// <param name="checking">The check runs now.</param>
    /// <param name="notRun">The check was wanted but could not run (or it is the CI UI test, which never runs it).</param>
    public static LeakState Leak(EnvironmentFacts? f, bool guardOn, LeakVerdict? now, bool checking, bool notRun)
    {
        if (guardOn) return LeakState.GuardOn;
        if (now is { } v) return v switch { LeakVerdict.Leak => LeakState.Found, LeakVerdict.Clean => LeakState.NotFound, _ => LeakState.Unclear };
        if (checking) return LeakState.Checking;
        return f?.TokenLeak switch
        {
            TokenLeakStatus.Leaks => LeakState.Found,
            TokenLeakStatus.Clean => LeakState.NotFound,
            TokenLeakStatus.NotAffected => LeakState.NotAffected,
            TokenLeakStatus.WorkedAroundAlready => LeakState.WorkedAround,
            TokenLeakStatus.NeedsTest when !notRun => LeakState.Checking,
            _ => LeakState.NotChecked,
        };
    }

    /// <summary>Whether setup runs the token-leak check: the facts say this build needs one, and nothing answered it yet.</summary>
    public static bool NeedsCheck(EnvironmentFacts? f, bool guardOn, LeakVerdict? now) =>
        f is { TokenLeak: TokenLeakStatus.NeedsTest } && !guardOn && now is null;
}

/// <summary>
/// The Standby cache step's four choices and the two settings they stand for (0 = that rule is off): "On a schedule"
/// clears every N hours, "At a pool size" when the kernel pool reaches N GB, "Whichever comes first" both, and "Decide
/// later" leaves automatic clearing off (PoolWatch keeps watching and suggests it when it helps). Pure.
/// </summary>
internal static class CacheChoices
{
    public static readonly IReadOnlyList<double> HourOptions = [1, 2, 3, 4, 6, 8, 12, 24];
    public static readonly IReadOnlyList<double> GbOptions = [2, 4, 6, 8, 12, 16, 24, 32];

    /// <summary>The list a field offers, with <paramref name="current"/> in it when it is a value of its own (set in Settings).</summary>
    public static IReadOnlyList<double> Options(IReadOnlyList<double> list, double current) =>
        current > 0 && !list.Contains(current) ? list.Append(current).Order().ToList() : list;

    /// <summary>
    /// What the settings hold now, as a choice and its two numbers. A rule that is off keeps the default number for its
    /// field (1 hour, 8 GB, as <see cref="Settings"/> starts), so the other choices show a value.
    /// </summary>
    public static (CacheChoice Choice, double Hours, double PoolGb) Read(Settings s)
    {
        var defaults = new Settings();
        double hours = s.AutoClearEveryHours > 0 ? s.AutoClearEveryHours : defaults.AutoClearEveryHours;
        double gb = s.AutoClearPoolGb > 0 ? s.AutoClearPoolGb : defaults.AutoClearPoolGb;
        var choice = !s.AutoClearEnabled ? CacheChoice.Later : (s.AutoClearEveryHours > 0, s.AutoClearPoolGb > 0) switch
        {
            (true, true) => CacheChoice.Either,
            (true, false) => CacheChoice.Schedule,
            (false, true) => CacheChoice.PoolSize,
            _ => CacheChoice.Later,
        };
        return (choice, hours, gb);
    }

    /// <summary>
    /// The recommended choice, on every PC: whichever comes first, as the approved design marks it. It does not depend on
    /// the scan, so it never moves while the step is shown.
    /// </summary>
    public const CacheChoice Recommended = CacheChoice.Either;

    /// <summary>
    /// The choice the step opens with: what is in effect when automatic clearing is on; on the first run with it off, the
    /// recommended one; opened again with it off, "Decide later" (what is in effect).
    /// </summary>
    public static CacheChoice Initial(Settings s, bool firstRun) =>
        s.AutoClearEnabled ? Read(s).Choice : firstRun ? Recommended : CacheChoice.Later;

    /// <summary>The settings a choice writes: on with its rules, or (Decide later) off, the numbers left as they are.</summary>
    public static (bool Enabled, double? EveryHours, double? PoolGb) Writes(CacheChoice choice, double hours, double gb) => choice switch
    {
        CacheChoice.Schedule => (true, hours, 0),
        CacheChoice.PoolSize => (true, 0, gb),
        CacheChoice.Either => (true, hours, gb),
        _ => (false, null, null),
    };

    /// <summary>
    /// The settings already hold what the choice would write, with the urgent clear as <paramref name="urgent"/> says
    /// (null: as it is). "Decide later" writes no urgent clear: it leaves the switch as it is.
    /// </summary>
    public static bool InEffect(Settings s, CacheChoice choice, double hours, double gb, bool? urgent = null)
    {
        var (enabled, every, size) = Writes(choice, hours, gb);
        return enabled
            ? s.AutoClearEnabled && s.AutoClearEveryHours == every && s.AutoClearPoolGb == size && (urgent is not { } u || s.AutoClearUrgent == u)
            : !s.AutoClearEnabled;
    }

    /// <summary>The timeline's words for the urgent clear as a choice that clears writes it: ", and at once while the non-paged pool is over its limit and rising", or ", without the urgent clear".</summary>
    public static string UrgentWords(bool urgent) => urgent ? Core.Changes.ChangeWords.AutoClearUrgent : ", without the urgent clear";

    /// <summary>The Ready step's line: "Emptied every hour, or at 8 GB", "Emptied every 2 hours", "Emptied at 8 GB", "PoolWatch suggests when".</summary>
    public static string Summary(Settings s)
    {
        if (!s.AutoClearEnabled || (s.AutoClearEveryHours <= 0 && s.AutoClearPoolGb <= 0)) return "AI Dev Companion suggests when";
        string? every = s.AutoClearEveryHours > 0 ? (s.AutoClearEveryHours == 1 ? "every hour" : $"every {SetupText.Hours(s.AutoClearEveryHours)}") : null;
        string? size = s.AutoClearPoolGb > 0 ? $"at {SetupText.Gb(s.AutoClearPoolGb)}" : null;
        return "Emptied " + (every, size) switch { ({ } e, { } g) => $"{e}, or {g}", ({ } e, null) => e, _ => size };
    }

    /// <summary>The timeline's words for a choice that turns clearing on: "every 1 hour, or at 8 GB".</summary>
    public static string Words(CacheChoice choice, double hours, double gb) => choice switch
    {
        CacheChoice.Schedule => $"every {SetupText.Hours(hours)}",
        CacheChoice.PoolSize => $"when the kernel pool reaches {SetupText.Gb(gb)}",
        CacheChoice.Either => $"every {SetupText.Hours(hours)}, or when the kernel pool reaches {SetupText.Gb(gb)}",
        _ => "off",
    };
}
