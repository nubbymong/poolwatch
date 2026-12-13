using PoolWatch.Core.Setup;
using PoolWatch.Core.TokenGuard;

namespace PoolWatch.Core.Recommendations;

/// <summary>
/// The one recommendations model: the setup guide's rows (every first-run item with its state) and the Simple view's
/// suggestions (offers only, each backed by evidence PoolWatch saw, never one the owner hid in the last 30 days). Pure.
/// </summary>
public static class RecommendationRules
{
    public static readonly TimeSpan DismissFor = TimeSpan.FromDays(30);
    public const int MaxTitle = 60, MaxWhy = 240, MaxButton = 16;

    /// <summary>Also the order of the Simple view's suggestions (lowest first).</summary>
    private const int TokenGuardPriority = 10, ReplaceTaskPriority = 20, HourlyPriority = 30, CheckLeakPriority = 35, SignInPriority = 40,
        ReportPriority = 50, LinksPriority = 55, ServicesPriority = 60, DefenderPriority = 70, ShortcutPriority = 80;

    private const string TokenGuardTitle = "Protect this PC from the Windows token leak";
    private const string TradeOff = "With it on, any app may bring its window to the front.";

    /// <summary>
    /// The setup guide's rows, in order: start at sign-in; your RAMMap clear task replaced, or else the hourly clear; the
    /// token-leak guard (offered only when this build leaks); the optional services that are running. Empty until the first
    /// scan has finished (the guide shows its facts first).
    /// </summary>
    public static IReadOnlyList<Recommendation> FirstRun(RecommendationInputs i)
    {
        if (i.Facts is not { } f) return [];
        var rows = new List<Recommendation>
        {
            f.SignIn == SignInState.Starts ? Done(SignIn(f.SignIn), "PoolWatch starts when you sign in.")
                : SignInStates.KeptOff(f.SignIn) ? Info(SignIn(f.SignIn), KeptOffText(f.SignIn)!)
                : f.InstalledInProgramFiles ? SignIn(f.SignIn)
                : Info(SignIn(f.SignIn), "This needs PoolWatch installed with its installer; it runs from another folder now."),
            // The two must never both run: with a RAMMap task of your own, replacing it IS the hourly clear.
            f.OwnClearTasks.Count > 0 ? ReplaceTask(i.AutoClearUrgent)
                : i.AutoClearOn ? Done(Hourly(i.AutoClearUrgent), "PoolWatch clears the cache automatically.")
                : Hourly(i.AutoClearUrgent),
            TokenGuardRow(i, f),
        };
        if (f.OptionalServicesRunning > 0) rows.Add(ServicesInfo(f));
        return rows;
    }

    /// <summary>
    /// Every offer the evidence backs (in memory or in the cached facts), never one hidden in the last 30 days, by priority,
    /// at most <paramref name="max"/>: what this PC could change, whether or not the Simple view shows it. The app shows
    /// <see cref="Current"/>; this whole list is the rules' own, read by their tests and the known issues' (each offer's
    /// evidence and words, including the ones setup now asks about instead).
    /// </summary>
    internal static IReadOnlyList<Recommendation> OnEvidence(RecommendationInputs i, int max = 3) =>
        Candidates(i).Where(r => !Hidden(i.Dismissed, r.Key, i.NowMs)).OrderBy(r => r.Priority).Take(max).ToList();

    /// <summary>
    /// The offers the Simple view shows ahead of its feature cards: only what PoolWatch found on this PC after setup and
    /// that one click puts right. The token-leak guard once the leak shows (a check, the token findings, or the known
    /// issue's evidence), the cache clear when it is off and clearing is shown to help (setup's "decide later"), and a
    /// report about an incident PoolWatch captured, and the links under AppData that leak inside the Claude and Codex apps
    /// (found by a look that runs on its own, so a tool that puts its link back later is offered again). What setup itself
    /// decides (starting at sign-in, a clear task of your own, Defender, the Codex shortcut, the services) is not drip-fed
    /// here.
    /// </summary>
    public static IReadOnlyList<Recommendation> Current(RecommendationInputs i, int max = 3) =>
        Candidates(i).Where(r => ShownLater.Contains(r.Id) && !Hidden(i.Dismissed, r.Key, i.NowMs)).OrderBy(r => r.Priority).Take(max).ToList();

    /// <summary>The offers <see cref="Current"/> may show.</summary>
    public static readonly IReadOnlySet<RecommendationId> ShownLater =
        new HashSet<RecommendationId> { RecommendationId.TokenLeakGuard, RecommendationId.HourlyCacheClear, RecommendationId.ReportIncident, RecommendationId.FixAppDataLinks };

    /// <summary>
    /// True while a key hidden at its moment is still within <see cref="DismissFor"/> of <paramref name="nowMs"/>, on the clock
    /// that only goes forward: setting the system clock back neither keeps a suggestion hidden longer nor, set forward, shows it
    /// again early.
    /// </summary>
    public static bool Hidden(IReadOnlyDictionary<string, Model.Moment> dismissed, string key, long nowMs) =>
        dismissed.TryGetValue(key, out var at) && nowMs - at.Ms < (long)DismissFor.TotalMilliseconds;

    private static IEnumerable<Recommendation> Candidates(RecommendationInputs i)
    {
        var f = i.Facts;
        bool leaksHere = i.LeakTestNow == LeakVerdict.Leak || (i.SavedVerdict == GuardResult.Leak && f is not null && i.SavedVerdictBuild == f.Build);
        if (!i.TokenGuardOn && (i.TokenSpawnLast24h || leaksHere || i.TokenLeakSeen))
            yield return TokenGuardOffer(leaksHere
                ? "PoolWatch's check found that this Windows build leaks a little of the kernel pool each time a program starts another. " + TradeOff
                : "Security tokens pile up in the kernel pool each time a program starts another: PoolWatch saw it " +
                  (i.TokenSpawnLast24h ? "in the last day. " : "in the last hour. ") + TradeOff);
        if (f is not null)
        {
            if (f.OwnClearTasks.Count > 0) yield return ReplaceTask(i.AutoClearUrgent);
            else if (!i.AutoClearOn) yield return Hourly(i.AutoClearUrgent);
            if (!i.TokenGuardOn && i.LeakTestNow is null && f.TokenLeak == TokenLeakStatus.NeedsTest && i.SavedVerdictBuild != f.Build)
                yield return new Recommendation(RecommendationId.CheckTokenLeak, "Check this Windows build for the token leak",
                    (i.SavedVerdictBuild is null ? "Some Windows 11 builds leak a little of the kernel pool each time a program starts another. "
                                                 : "Windows was updated since PoolWatch last checked for the token leak. ") +
                    "The check usually takes about 20 seconds and changes nothing.", "Check", RecommendationAction.CheckTokenLeak, CheckLeakPriority);
            if (f.SignIn != SignInState.Starts && !SignInStates.KeptOff(f.SignIn) && f.InstalledInProgramFiles) yield return SignIn(f.SignIn);
        }
        if (i.ReportableIncident is { } inc)
            yield return new Recommendation(RecommendationId.ReportIncident, "Report what PoolWatch found",
                Clip(inc.Headline, 130) + " A report can help get it fixed, and you read every word before anything is sent.",
                "Report", RecommendationAction.ReportIssue, ReportPriority) { Subject = inc.Id };
        if (i.AppDataLinksToFix > 0)
            yield return new Recommendation(RecommendationId.FixAppDataLinks, "Stop the leak through links under AppData",
                (i.AppDataLinksToFix == 1 ? "PoolWatch found a link" : $"PoolWatch found {i.AppDataLinksToFix} links") + " under AppData that the Claude " +
                "or Codex app's tools go through. Each use keeps a little of the kernel pool until a restart. PoolWatch shows each one and how to fix it.",
                "Review", RecommendationAction.Apply, LinksPriority);
        if (i.CostlyOptionalServices.Count > 0 || i.SaturationOfferedTurnOffLast24h)
            yield return new Recommendation(RecommendationId.ReviewServices, "Review the background services",
                i.CostlyOptionalServices.Count > 0
                    ? $"{Clip(i.CostlyOptionalServices[0], 60)} {(i.CostlyOptionalServices.Count > 1 ? $"and {i.CostlyOptionalServices.Count - 1} more " : "")}" +
                      "used noticeable processor time in the background over the last half hour. You can turn off the ones you do not need."
                    : "Your PC was overloaded in the last day, and a background service you may not need was among the busiest. You can turn it off.",
                "Review", RecommendationAction.OpenServices, ServicesPriority);
        // Performance mode only lets programs open files without waiting for the scan; Microsoft says it is not a remedy for
        // Defender's own processor or memory use, so the reason never promises that.
        if (f is not null && DefenderRoots(i, f) is { Count: > 0 } roots)
            yield return new Recommendation(RecommendationId.DefenderDevDrive, "Less waiting for Microsoft Defender on your Dev Drive",
                (i.FileSystemMetadataGrewLast24h ? "File activity made the kernel pool grow in the last day, and Microsoft Defender checks"
                                                 : "Microsoft Defender was busy in the last half hour, and it checks") +
                " each file on your Dev Drive before it opens. On a trusted Dev Drive it can check just after, so programs wait less. " +
                "Here is how to set it up yourself.",
                "Show me how", RecommendationAction.ShowInstructions, DefenderPriority) { Instructions = DefenderAdvice.Text(roots) };
        if (f is { ChatGptInstalled: true } && i.ChatGptLauncherInstalled && !i.ChatGptShortcutMade && i.ChatGptNamedInGrowth)
            yield return new Recommendation(RecommendationId.ChatGptShortcut, "Start Codex without its shader cache",
                "PoolWatch linked the Codex app to growth of the kernel pool. Some users found the Codex app uses less of the kernel pool when it " +
                "starts without its GPU shader disk cache (found by Faarfarin on GitHub). The shortcut starts it that way.",
                "Create shortcut", RecommendationAction.Apply, ShortcutPriority);
    }

    /// <summary>
    /// The Dev Drives the Defender advice is for: Defender's real-time protection is on, a Dev Drive is not trusted or
    /// performance mode is off, and there is evidence it costs (file-system metadata grew in the last day, or Defender's
    /// process averaged a quarter of a core). The untrusted drives, or every Dev Drive when performance mode is off.
    /// </summary>
    private static List<string> DefenderRoots(RecommendationInputs i, EnvironmentFacts f)
    {
        var devDrives = f.Volumes.Where(v => v.IsDevDrive == true).ToList();
        if (devDrives.Count == 0 || f.DefenderRealTimeOn != true) return [];
        if (!i.FileSystemMetadataGrewLast24h && i.DefenderCoresAvg30Min is not >= 0.25) return [];
        // The drives Defender checks before a file opens, by the same rule as the impact scan (setup names the same drives).
        return devDrives.Where(v => Impact.ImpactRules.FromFacts.ScannedFirst(f.DefenderPerformanceModeOn, v.Trusted)).Select(v => v.Root).ToList();
    }

    // ------------------------------------------------------------------ the rows

    /// <summary>
    /// What is said of a logon task that a switch of its own keeps from running when you sign in (<see
    /// cref="SignInStates.KeptOff"/>: by you, or kept so when PoolWatch pointed it at its launcher), saying which: it is
    /// not offered again as a suggestion, and setting it up again is left to you. Null for any other state.
    /// </summary>
    public static string? KeptOffText(SignInState state) => state switch
    {
        SignInState.TaskOff => "Your AI Dev Companion logon task is turned off, so AI Dev Companion does not start when you sign in. To turn it on, " + SignInStates.TickInSettings + ".",
        SignInState.TriggerOff => "The sign-in trigger of your AI Dev Companion logon task is turned off, so AI Dev Companion does not start when you sign in. To turn it on, " +
                                  SignInStates.TickInSettings + ".",
        SignInState.NoTrigger => "Your AI Dev Companion logon task has no sign-in trigger, so AI Dev Companion does not start when you sign in. To have it start then, " +
                                 SignInStates.TickInSettings + ".",
        _ => null,
    };

    /// <summary>
    /// Why a logon task that is there does not start AI Dev Companion when you sign in, or may not, for a state where setting it up
    /// again replaces it (the setup guide's switch, the suggestion's Turn on); null for no task, and for the other states.
    /// </summary>
    public static string? ReplacedWhy(SignInState state) => state switch
    {
        SignInState.NotHighest => "Your AI Dev Companion logon task runs without highest privileges, so it cannot start AI Dev Companion.",
        SignInState.NotKnown => "PoolWatch could not read all of its logon task's settings.",
        SignInState.NotSafe => "PoolWatch asks about its logon task at each start; its question says why.",
        _ => null,
    };

    /// <summary>What setting the logon task up again does to one that is there (<see cref="ReplacedWhy"/>), after the guide's switch or the suggestion's button.</summary>
    public static string Replaces(string by) => $"{by} replaces it with one that starts PoolWatch when you sign in.";

    /// <summary>The offer to start at sign-in; for a task that is there, it says why it does not start PoolWatch and that Turn on replaces it.</summary>
    private static Recommendation SignIn(SignInState state) => new(RecommendationId.StartAtSignIn, "Start PoolWatch when you sign in",
        ReplacedWhy(state) is { } why ? why + " " + Replaces("Turn on") : "So it watches from the moment you sign in, without asking for permission each time.",
        "Turn on", RecommendationAction.Apply, SignInPriority);

    /// <summary>
    /// The hourly clear's offer. Its Turn on turns automatic clearing on, and with it the urgent clear while that setting
    /// is on (<paramref name="urgent"/>, <see cref="RecommendationInputs.AutoClearUrgent"/>): the offer carries that, and
    /// its card says so under the reason (<see cref="Recommendation.TurnsOnUrgentClear"/>).
    /// </summary>
    private static Recommendation Hourly(bool urgent) => new(RecommendationId.HourlyCacheClear, "Clear the cache every hour",
        "Windows keeps details of recently used files in the kernel pool, and on some PCs that grows by gigabytes. An hourly clear " +
        "frees it; your files are not touched.", "Turn on", RecommendationAction.Apply, HourlyPriority) { TurnsOnUrgentClear = urgent };

    /// <summary>Replacing your RAMMap clear task with the hourly clear: as <see cref="Hourly"/>, it turns the urgent clear on too while that setting is on.</summary>
    private static Recommendation ReplaceTask(bool urgent) => new(RecommendationId.ReplaceClearTask, "Let PoolWatch replace your RAMMap clear task",
        "A task of your own clears the cache with RAMMap. PoolWatch can do it every hour instead and show what each clear freed. " +
        "Your task is saved, so you can put it back.", "Replace", RecommendationAction.Apply, ReplaceTaskPriority) { TurnsOnUrgentClear = urgent };

    private static Recommendation TokenGuardOffer(string why) =>
        new(RecommendationId.TokenLeakGuard, TokenGuardTitle, why, "Turn on", RecommendationAction.Apply, TokenGuardPriority);

    /// <summary>The guide's token row: done when the guard is on; offered only when this build leaks; else what is known.</summary>
    private static Recommendation TokenGuardRow(RecommendationInputs i, EnvironmentFacts f)
    {
        if (i.TokenGuardOn) return Done(TokenGuardOffer(""), "The token-leak guard is on.");
        var status = i.LeakTestNow switch
        {
            LeakVerdict.Leak => TokenLeakStatus.Leaks,
            LeakVerdict.Clean => TokenLeakStatus.Clean,
            LeakVerdict.Unclear => (TokenLeakStatus?)null,
            _ => f.TokenLeak,
        };
        return status switch
        {
            TokenLeakStatus.Leaks => TokenGuardOffer("This Windows build leaks a little of the kernel pool each time a program starts another. The guard turns on the " +
                                                     "Windows setting that stops it, each time PoolWatch starts. " + TradeOff),
            TokenLeakStatus.NeedsTest => TokenGuardOffer("Checking whether this Windows build has the token leak (usually about 20 seconds)...") with
            {
                Button = "", Action = RecommendationAction.CheckTokenLeak, State = RecommendationState.Checking,
            },
            TokenLeakStatus.NotAffected => Info(TokenGuardOffer(""), "This Windows build does not have the token leak."),
            // One clean check is not proof (the guard tests again at each logon), so the line says what was found, no more.
            TokenLeakStatus.Clean => Info(TokenGuardOffer(""), "PoolWatch's check found no token leak on this Windows build."),
            TokenLeakStatus.WorkedAroundAlready => Info(TokenGuardOffer(""), "Something on this PC already works around the token leak."),
            TokenLeakStatus.Unknown => Info(TokenGuardOffer(""), "PoolWatch could not check for the token leak."),
            _ => Info(TokenGuardOffer(""), "The token-leak check gave no clear answer. PoolWatch suggests the guard if it sees the leak later."),
        };
    }

    private static Recommendation ServicesInfo(EnvironmentFacts f)
    {
        var names = f.OptionalServiceExamples.Take(2).Select(n => Clip(n, 50)).ToList();
        string examples = names.Count > 0 ? $" (for example {string.Join(", ", names)})" : "";
        string count = f.OptionalServicesRunning == 1 ? "1 background service you may not need is" : $"{f.OptionalServicesRunning} background services you may not need are";
        return new Recommendation(RecommendationId.ReviewServices, "Background services", $"{count} running{examples}. You can review them any time " +
            "in Advanced view, Services.", "", RecommendationAction.OpenServices, ServicesPriority) { State = RecommendationState.Info };
    }

    /// <summary>A row that is already so: no button, so it turns nothing on.</summary>
    private static Recommendation Done(Recommendation r, string why) => r with { Why = why, Button = "", State = RecommendationState.Done, TurnsOnUrgentClear = false };

    /// <summary>A plain line: no button, so it turns nothing on.</summary>
    private static Recommendation Info(Recommendation r, string why) => r with { Why = why, Button = "", State = RecommendationState.Info, TurnsOnUrgentClear = false };

    /// <summary>A text cut at a word to at most <paramref name="max"/> characters, marked with "...".</summary>
    private static string Clip(string s, int max)
    {
        if (s.Length <= max) return s;
        int cut = s.LastIndexOf(' ', max - 3);
        return s[..(cut > max / 2 ? cut : max - 3)].TrimEnd(' ', ',', ';', '.') + "...";
    }
}
