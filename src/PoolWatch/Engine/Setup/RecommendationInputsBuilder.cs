using System.Globalization;
using PoolWatch.Analysis;
using PoolWatch.Core;
using PoolWatch.Core.Cache;
using PoolWatch.Core.Correlation;
using PoolWatch.Core.Detection;
using PoolWatch.Core.Findings;
using PoolWatch.Core.Identity;
using PoolWatch.Core.Incidents;
using PoolWatch.Core.Knowledge;
using PoolWatch.Core.Model;
using PoolWatch.Core.Recommendations;
using PoolWatch.Core.Services;
using PoolWatch.Core.Setup;
using PoolWatch.Core.TokenGuard;
using PoolWatch.Core.Util;
using PoolWatch.Native;
using PoolWatch.Ui;

namespace PoolWatch.Engine.Setup;

/// <summary>
/// Gathers <see cref="RecommendationInputs"/> from what PoolWatch already holds in memory (incidents, findings, process
/// costs, settings) and the cached facts. Nothing is scanned, enumerated or queried for it: cheap enough for the Simple
/// view's once-a-minute refresh. Read under the locks the window uses (the history lock, the cost history's own).
/// </summary>
internal static class RecommendationInputsBuilder
{
    /// <summary>
    /// The file-system metadata tags (ReFS, NTFS, the minifilter manager, the memory manager's file structures, the cache
    /// manager's views): their growth is what Defender's scanning of a busy Dev Drive adds to.
    /// </summary>
    internal static readonly IReadOnlySet<PoolTag> FileSystemMetadataTags =
        new[] { "Reff", "RefF", "Ntff", "NtfF", "MSPi", "MSeb", "MSb+", "MSde", "MSpa", "FMfn", "FMsl", "FMfc", "MmSt", "CcVl" }.Select(PoolTag.Parse).ToHashSet();

    public static readonly TimeSpan ReportableFor = TimeSpan.FromDays(7);

    /// <summary>The window the processor-time evidence is averaged over ("over the last half hour").</summary>
    private static readonly TimeSpan CostWindow = TimeSpan.FromMinutes(30);

    /// <param name="chatGptShortcutMade">The change list holds a ChatGPT shortcut PoolWatch made.</param>
    /// <param name="chatGptLauncherInstalled">The ChatGPT launcher script is installed next to PoolWatch.</param>
    /// <param name="leakTestNow">This session's token-leak check, when one ran.</param>
    /// <param name="now">Both clocks now: the last day's findings and incidents, the last week's reportable one and how long a hidden
    /// suggestion stays hidden are timed on the forward one; the rules are given both.</param>
    public static RecommendationInputs Build(MonitorEngine engine, AnalysisPipeline analysis, EnvironmentFacts? facts, RecommendationStore store,
        bool chatGptShortcutMade, bool chatGptLauncherInstalled, LeakVerdict? leakTestNow, Moment now)
    {
        var d = analysis.Diagnostics;
        var nowUtc = now.Utc;
        var dismissed = store.Dismissed;
        facts = WithClearTasksNow(facts, d.Cache.HelperStatus);
        var saved = d.Guard.ReadState();
        var lastDay = d.Findings.Within(TimeSpan.FromDays(1), now);
        // What the token leak's known issue is matched against, read before the history's lock (as Pool causes reads it).
        var clears = d.Cache.History();
        var running = engine.Registry.LiveRecords();
        // Windows' foreground lock timeout now: 0 stops the token leak, so the guard is never offered for growth it cannot help
        // (WithTokenLeakSeen, tested with each value; this read is the live one).
        uint? lockTimeout = TokenGuardNative.GetForegroundLockTimeout();
        bool metadataGrew, chatGptNamed;
        (string Id, string Dir, string Headline)? reportable;
        lock (analysis.History.SyncRoot)
        {
            var incidents = analysis.Incidents.All.Where(i => i.Kind is IncidentKind.Growth or IncidentKind.NonPagedTotal).ToList();
            metadataGrew = MetadataGrewLastDay(incidents, now)
                           || analysis.Detector.Status.Values.Any(s => s.State == TagState.Growing && FileSystemMetadataTags.Contains(s.Tag));
            chatGptNamed = incidents.Any(NamesChatGpt);
            reportable = Reportable(incidents, dismissed, now);
        }
        var inputs = new RecommendationInputs
        {
            NowUtc = nowUtc, NowMs = now.Ms, Facts = facts, AutoClearOn = engine.Settings.AutoClearEnabled, AutoClearUrgent = engine.Settings.UrgentAsOffered(),
            TokenGuardOn = engine.Settings.TokenGuardEnabled,
            LeakTestNow = leakTestNow, SavedVerdictBuild = saved?.Build, SavedVerdict = saved?.Result,
            TokenSpawnLast24h = lastDay.Any(f => f.Kind == FindingKind.TokenSpawn && f.Severity >= FindingSeverity.Warning),
            SaturationOfferedTurnOffLast24h = lastDay.Any(f => f.Kind == FindingKind.Saturation && f.Data.TryGetValue("offerTurnOff", out var offer) && offer is true),
            FileSystemMetadataGrewLast24h = metadataGrew,
            DefenderCoresAvg30Min = running.FirstOrDefault(r => r.Image.Equals("MsMpEng.exe", StringComparison.OrdinalIgnoreCase)) is { } defender
                ? CoresOverWhole(d.Costs, defender.Key, CostWindow, ProcessCostHistory.ClockNow()) : null,
            CostlyOptionalServices = CostlyOptionalServices(engine, d, ProcessCostHistory.ClockNow()), ReportableIncident = reportable, ChatGptNamedInGrowth = chatGptNamed,
            ChatGptLauncherInstalled = chatGptLauncherInstalled, ChatGptShortcutMade = chatGptShortcutMade, Dismissed = dismissed,
        };
        return WithTokenLeakSeen(inputs, analysis.History, clears, lockTimeout, running);
    }

    /// <summary>
    /// A file-system metadata tag's growth incident opened in the last day before <paramref name="now"/>, on the clock that
    /// only goes forward (<see cref="Incident.OpenedMs"/>).
    /// </summary>
    internal static bool MetadataGrewLastDay(IEnumerable<Incident> incidents, Moment now) =>
        incidents.Any(i => FileSystemMetadataTags.Contains(i.Tag) && now.Ms - i.OpenedMs <= (long)TimeSpan.FromDays(1).TotalMilliseconds);

    /// <summary>
    /// <paramref name="inputs"/> with <see cref="RecommendationInputs.TokenLeakSeen"/> set: the token leak's known issue
    /// matches what <paramref name="history"/> holds (<see cref="TokenLeakWatch.Seen"/>): security tokens grew at the pack's
    /// rate over the last hour, measured across PoolWatch's own <paramref name="clears"/>, on a build the pack names, while
    /// the setting that stops the leak is not on (<paramref name="liveForegroundLockTimeout"/> is not 0). Takes the
    /// history's lock.
    /// </summary>
    internal static RecommendationInputs WithTokenLeakSeen(RecommendationInputs inputs, Core.History.History history, IReadOnlyList<ClearRecord> clears,
        uint? liveForegroundLockTimeout, IEnumerable<ProcessRecord> running)
    {
        // The shipped token-leak rule decides whether the guard can be offered. Updated knowledge can explain the offer.
        var knowledge = KnowledgeBase.Embedded();
        KnowledgeEvidence evidence;
        lock (history.SyncRoot)
            evidence = KnowledgeEvidence.Gather(knowledge, history, clears, CacheClearer.MeasureAfter, inputs, liveForegroundLockTimeout, running);
        return inputs with { TokenLeakSeen = TokenLeakWatch.Seen(knowledge, evidence) };
    }

    /// <summary>
    /// The cached facts brought up to date with the hourly clear-task check, since they may be a day old: a clear task of
    /// your own that the check no longer finds is gone, and one it finds that the scan did not see is there (its
    /// description stands in for the path: the rules only count the tasks, and replacing one reads Task Scheduler again).
    /// </summary>
    internal static EnvironmentFacts? WithClearTasksNow(EnvironmentFacts? facts, CacheHelper.Status? now) => (facts, now) switch
    {
        ({ OwnClearTasks.Count: > 0 } f, { LegacyTaskPresent: false }) => f with { OwnClearTasks = [] },
        ({ OwnClearTasks.Count: 0 } f, { LegacyTaskPresent: true, LegacyTaskText: { } task }) => f with { OwnClearTasks = [task] },
        _ => facts,
    };

    /// <summary>
    /// A process's average cores over the whole of the last <paramref name="span"/>, or null when it was not tracked that
    /// long (idle, or busy only for a while): a minute's burst is not "over the last half hour". Takes the history's lock.
    /// <paramref name="now"/> is on the history's clock (<see cref="ProcessCostHistory.ClockNow"/>).
    /// </summary>
    internal static double? CoresOverWhole(ProcessCostHistory costs, ProcessKey key, TimeSpan span, TimeSpan now)
    {
        lock (costs)
            return costs.Average(key, span, now) is { } avg && avg.covered >= span - ProcessCostHistory.Step ? avg.cores : null;
    }

    /// <summary>
    /// The newest growth incident closed in the last 7 days (on the clock that only goes forward) whose likely cause has at
    /// least some evidence, and not hidden: its id (also its folder name), folder and a plain headline. History lock held.
    /// </summary>
    internal static (string Id, string Dir, string Headline)? Reportable(IEnumerable<Incident> incidents, IReadOnlyDictionary<string, Moment> dismissed, Moment now)
    {
        foreach (var i in incidents.Where(i => i.ClosedMs is { } c && now.Ms - c <= (long)ReportableFor.TotalMilliseconds).OrderByDescending(i => i.ClosedMs))
        {
            if (UiData.CauseOf(i) is not { level: >= Confidence.Correlated } cause) continue;
            if (RecommendationRules.Hidden(dismissed, Recommendation.KeyOf(RecommendationId.ReportIncident, i.Id), now.Ms)) continue;
            string at = i.OnsetUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            // What PoolWatch's own clears freed of it is their result: the growth counts it, and says so. A clear that emptied
            // more of the tag than it grew freed it "of the tag that grew", not of the growth.
            string of = i.ClearedBytes > i.Growth ? "the tag that grew" : "it";
            string own = i.ClearedBytes > 0 ? $" ({Fmt.OwnClearsFreed(i.ClearedBytes, i.ClearedAtUtc, seconds: false)} of {of})" : "";
            return (i.Id, i.Dir, $"Kernel pool grew {Fmt.Bytes(i.Growth)} at {at}{own}; the likely cause is {cause.name}, {PlainWords.ConfidencePhrase(cause.level)}.");
        }
        return null;
    }

    /// <summary>
    /// Whether ChatGPT desktop (a process of an OpenAI Store package) is a likely cause of a growth incident: one of the top
    /// three trace owners (confirmed by the trace), or of the top three meaningful owners or suspects with at least some
    /// evidence. A weak ranking only says it was active, which does not link it to the growth.
    /// </summary>
    internal static bool NamesChatGpt(Incident inc) =>
        (inc.TraceOwners ?? []).Take(3).Any(o => IsChatGpt(o.Owner))
        || (inc.Owners ?? []).Where(o => o.Meaningful).Take(3)
            .Any(o => o.Confidence >= Confidence.Correlated && (IsChatGpt(o.Owner) || o.Members.Any(m => IsChatGptImage(m.ImagePath))))
        || inc.Suspects.Take(3).Any(s => s.Confidence >= Confidence.Correlated && IsChatGptImage(s.ImagePath));

    private static bool IsChatGpt(Owner o) => o.Key.Equals("app:chatgpt", StringComparison.OrdinalIgnoreCase) || o.Name.StartsWith("OpenAI.", StringComparison.OrdinalIgnoreCase);

    private static bool IsChatGptImage(string? imagePath) => imagePath?.Contains(@"\WindowsApps\OpenAI.", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// The running optional services (on the catalogue) whose share of their process averaged at least 0.1 core over the
    /// whole of the last 30 minutes: all of it in a process of its own, an even part of a shared host. Costliest first.
    /// </summary>
    private static List<string> CostlyOptionalServices(MonitorEngine engine, Analysis.Diagnostics d, TimeSpan now)
    {
        var services = engine.Services;
        var perPid = services.Where(s => s.ProcessId > 0).GroupBy(s => s.ProcessId).ToDictionary(g => g.Key, g => g.Count());
        var costly = new List<(string Name, double Cores)>();
        foreach (var s in services)
        {
            if (s.ProcessId <= 0 || d.Services.Catalogue.Find(s.Name) is null || engine.Registry.GetLive(s.ProcessId) is not { } host) continue;
            if (CoresOverWhole(d.Costs, host.Key, CostWindow, now) is not { } cores) continue;
            double share = ServiceCosts.Share((cores, 0), perPid[s.ProcessId]).cores;
            if (share >= 0.1) costly.Add((s.DisplayName, share));
        }
        return costly.OrderByDescending(c => c.Cores).Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
