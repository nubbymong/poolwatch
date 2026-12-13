using System.Text.RegularExpressions;
using PoolWatch.Core;
using PoolWatch.Core.Model;
using PoolWatch.Core.Recommendations;
using PoolWatch.Core.Setup;
using PoolWatch.Core.TokenGuard;

namespace PoolWatch.Tests;

/// <summary>
/// The recommendations model: the setup guide's first-run rows, every offer the evidence backs (each only on its evidence,
/// at most three, by priority, never one hidden in the last 30 days, in plain words), and the few of them the Simple view
/// shows after setup.
/// </summary>
public class RecommendationRulesTests
{
    private static readonly DateTime Now = new(2026, 10, 28, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>A PC where nothing is suggested: everything set up, no evidence of anything.</summary>
    private static EnvironmentFacts Facts() => new()
    {
        ScannedUtc = Now.AddHours(-1), WindowsName = "Windows 11 Pro", DisplayVersion = "25H2", Build = "26220.7344", Architecture = "x64",
        RamBytes = 32L << 30, Volumes = [new(@"C:\", "NTFS", false, null)], TokenLeak = TokenLeakStatus.NotAffected,
        SignIn = SignInState.Starts, InstalledInProgramFiles = true,
    };

    private static RecommendationInputs Quiet(EnvironmentFacts? facts = null) =>
        new() { NowUtc = Now, NowMs = Clocks.At(Now).Ms, Facts = facts ?? Facts(), AutoClearOn = true, TokenGuardOn = false };

    private static List<RecommendationId> Ids(RecommendationInputs i, int max = 100) => RecommendationRules.OnEvidence(i, max).Select(r => r.Id).ToList();

    private static Recommendation Row(RecommendationInputs i, RecommendationId id) => RecommendationRules.FirstRun(i).Single(r => r.Id == id);

    // ------------------------------------------------------------------ first run

    [Fact]
    public void TheGuideListsTheFirstRunRowsInOrder()
    {
        var i = Quiet(Facts() with { SignIn = SignInState.NoTask, OptionalServicesRunning = 4, OptionalServiceExamples = ["Fax", "Xbox Live Auth Manager", "Retail Demo"] }) with { AutoClearOn = false };
        var rows = RecommendationRules.FirstRun(i);
        Assert.Equal([RecommendationId.StartAtSignIn, RecommendationId.HourlyCacheClear, RecommendationId.TokenLeakGuard, RecommendationId.ReviewServices],
            rows.Select(r => r.Id));
        Assert.Equal(RecommendationState.Offer, rows[0].State);
        Assert.Equal("Start AI Dev Companion when you sign in", rows[0].Title);
        Assert.Equal("Clear the cache every hour", rows[1].Title);
        Assert.Equal(RecommendationState.Info, rows[3].State);
        Assert.Equal("4 background services you may not need are running (for example Fax, Xbox Live Auth Manager). You can review them any time in Advanced view, Services.", rows[3].Why);
        Assert.Empty(RecommendationRules.FirstRun(i with { Facts = null })); // the guide shows its rows once the scan is in
    }

    [Fact]
    public void YourOwnClearTaskReplacesTheHourlyRow()
    {
        var i = Quiet(Facts() with { OwnClearTasks = [@"\RAMMap standby"] }) with { AutoClearOn = false };
        var rows = RecommendationRules.FirstRun(i);
        Assert.Contains(rows, r => r.Id == RecommendationId.ReplaceClearTask && r.State == RecommendationState.Offer);
        Assert.DoesNotContain(rows, r => r.Id == RecommendationId.HourlyCacheClear); // the two must never both run

        Assert.Equal(RecommendationState.Done, Row(Quiet(), RecommendationId.HourlyCacheClear).State);
    }

    /// <summary>
    /// Turn on, on the hourly clear's card, and Replace, on the RAMMap task's, turn automatic clearing on, and with it the
    /// urgent clear while its setting is on (on by default). The offer carries that, so its card says so before the click
    /// (the Simple view's card, under its reason), also where a known issue's words or what a clear freed take the place of
    /// the rules' own reason. With the setting off, neither does; no other offer, and no row without a button, ever does.
    /// </summary>
    [Fact]
    public void TheOffersThatTurnClearingOnCarryTheUrgentClearWhileItsSettingIsOn()
    {
        foreach (bool urgent in new[] { true, false })
        {
            var off = Quiet() with { AutoClearOn = false, AutoClearUrgent = urgent };
            var hourly = RecommendationRules.Current(off).Single(r => r.Id == RecommendationId.HourlyCacheClear);
            Assert.Equal(urgent, hourly.TurnsOnUrgentClear);
            Assert.Equal(urgent, Row(off, RecommendationId.HourlyCacheClear).TurnsOnUrgentClear);
            Assert.Equal(urgent, (hourly with { Why = "ReFS file records grew 400 MB in the last hour." }).TurnsOnUrgentClear); // kept with another reason
            var task = off with { Facts = Facts() with { OwnClearTasks = [@"\RAMMap standby"] } };
            Assert.Equal(urgent, RecommendationRules.OnEvidence(task).Single(r => r.Id == RecommendationId.ReplaceClearTask).TurnsOnUrgentClear);
            Assert.Equal(urgent, Row(task, RecommendationId.ReplaceClearTask).TurnsOnUrgentClear);
            Assert.All(RecommendationRules.OnEvidence(Everything() with { AutoClearUrgent = urgent }, max: 100)
                    .Where(r => r.Id is not (RecommendationId.HourlyCacheClear or RecommendationId.ReplaceClearTask)),
                r => Assert.False(r.TurnsOnUrgentClear, r.Title));
            // Clearing on already: the guide's row is done, with no button, and turns nothing on.
            Assert.False(Row(Quiet() with { AutoClearUrgent = urgent }, RecommendationId.HourlyCacheClear).TurnsOnUrgentClear);
        }
        Assert.False(new RecommendationInputs { NowUtc = Now, NowMs = Clocks.At(Now).Ms }.AutoClearUrgent); // set by the app from the setting
    }

    [Fact]
    public void SignInIsDoneOrOnlyInfoWhenItCannotBeOffered()
    {
        Assert.Equal(RecommendationState.Done, Row(Quiet(), RecommendationId.StartAtSignIn).State);
        var notInstalled = Row(Quiet(Facts() with { SignIn = SignInState.NoTask, InstalledInProgramFiles = false }), RecommendationId.StartAtSignIn);
        Assert.Equal(RecommendationState.Info, notInstalled.State);
        Assert.Equal("", notInstalled.Button);
        Assert.Contains("Program Files", notInstalled.Why);
        Assert.Contains("installer", notInstalled.Why);
    }

    [Fact]
    public void TheGuardIsOfferedOnlyWhenThisBuildLeaks()
    {
        foreach (var status in Enum.GetValues<TokenLeakStatus>())
        {
            var row = Row(Quiet(Facts() with { TokenLeak = status }), RecommendationId.TokenLeakGuard);
            var expected = status switch
            {
                TokenLeakStatus.Leaks => RecommendationState.Offer,
                TokenLeakStatus.NeedsTest => RecommendationState.Checking,
                _ => RecommendationState.Info,
            };
            Assert.Equal(expected, row.State);
        }
        // When it is offered, it says when the guard acts: each time PoolWatch starts (Windows resets the setting at each
        // sign-in, but PoolWatch may start at other times, and may not start at a sign-in).
        var offered = Row(Quiet(Facts() with { TokenLeak = TokenLeakStatus.Leaks }), RecommendationId.TokenLeakGuard);
        Assert.Contains("The guard turns on the Windows setting that stops it, each time the app starts.", offered.Why);
        Assert.DoesNotContain("sign-in", offered.Why);
        var checking = Row(Quiet(Facts() with { TokenLeak = TokenLeakStatus.NeedsTest }), RecommendationId.TokenLeakGuard);
        Assert.Equal(RecommendationAction.CheckTokenLeak, checking.Action);
        Assert.Equal("Checking whether this Windows build has the token leak (usually about 20 seconds)...", checking.Why);
        Assert.Equal("Something on this PC already works around the token leak.",
            Row(Quiet(Facts() with { TokenLeak = TokenLeakStatus.WorkedAroundAlready }), RecommendationId.TokenLeakGuard).Why);
        Assert.Equal("The check found no token leak on this Windows build.", // what one clean check shows, no more
            Row(Quiet(Facts() with { TokenLeak = TokenLeakStatus.Clean }), RecommendationId.TokenLeakGuard).Why);

        // This session's check is newer than the scan; the guard on is done whatever the build.
        var afterCheck = Quiet(Facts() with { TokenLeak = TokenLeakStatus.NeedsTest });
        Assert.Equal(RecommendationState.Offer, Row(afterCheck with { LeakTestNow = LeakVerdict.Leak }, RecommendationId.TokenLeakGuard).State);
        Assert.Equal(RecommendationState.Info, Row(afterCheck with { LeakTestNow = LeakVerdict.Clean }, RecommendationId.TokenLeakGuard).State);
        Assert.Equal(RecommendationState.Info, Row(afterCheck with { LeakTestNow = LeakVerdict.Unclear }, RecommendationId.TokenLeakGuard).State);
        Assert.Equal(RecommendationState.Done, Row(afterCheck with { TokenGuardOn = true }, RecommendationId.TokenLeakGuard).State);
    }

    // ------------------------------------------------------------------ later, on evidence

    [Fact]
    public void NothingIsSuggestedWithoutEvidence()
    {
        Assert.Empty(RecommendationRules.OnEvidence(Quiet()));
        Assert.Empty(RecommendationRules.OnEvidence(Quiet() with { Facts = null, AutoClearOn = false }));
    }

    [Fact]
    public void TheGuardOnTokenFindingsOrALeakVerdictForThisBuild()
    {
        Assert.Equal([RecommendationId.TokenLeakGuard], Ids(Quiet() with { TokenSpawnLast24h = true }));
        Assert.Equal([RecommendationId.TokenLeakGuard], Ids(Quiet() with { SavedVerdict = GuardResult.Leak, SavedVerdictBuild = "26220.7344" }));
        Assert.Equal([RecommendationId.TokenLeakGuard], Ids(Quiet() with { LeakTestNow = LeakVerdict.Leak }));
        Assert.Empty(Ids(Quiet() with { SavedVerdict = GuardResult.Leak, SavedVerdictBuild = "26100.1000" }));
        Assert.Empty(Ids(Quiet() with { SavedVerdict = GuardResult.CleanOnce, SavedVerdictBuild = "26220.7344" }));
        Assert.Empty(Ids(Quiet() with { TokenSpawnLast24h = true, TokenGuardOn = true }));
        Assert.Contains("saw it in the last day", RecommendationRules.OnEvidence(Quiet() with { TokenSpawnLast24h = true })[0].Why);
        // The known issue's own evidence (security tokens growing as the pack's rule asks) offers it too.
        Assert.Equal([RecommendationId.TokenLeakGuard], Ids(Quiet() with { TokenLeakSeen = true }));
        Assert.Contains("saw it in the last hour", RecommendationRules.OnEvidence(Quiet() with { TokenLeakSeen = true })[0].Why);
        Assert.Empty(Ids(Quiet() with { TokenLeakSeen = true, TokenGuardOn = true }));
    }

    [Fact]
    public void TheClearTaskAndTheHourlyClear()
    {
        Assert.Equal([RecommendationId.ReplaceClearTask], Ids(Quiet(Facts() with { OwnClearTasks = [@"\Empty standby"] }) with { AutoClearOn = false }));
        Assert.Equal([RecommendationId.ReplaceClearTask], Ids(Quiet(Facts() with { OwnClearTasks = [@"\Empty standby"] })));
        Assert.Equal([RecommendationId.HourlyCacheClear], Ids(Quiet() with { AutoClearOn = false }));
    }

    [Fact]
    public void TheCheckAfterAWindowsUpdate()
    {
        var needs = Quiet(Facts() with { TokenLeak = TokenLeakStatus.NeedsTest });
        var never = RecommendationRules.OnEvidence(needs).Single();
        Assert.Equal(RecommendationId.CheckTokenLeak, never.Id);
        Assert.Equal(RecommendationAction.CheckTokenLeak, never.Action);
        Assert.StartsWith("Some Windows 11 builds", never.Why);
        var updated = RecommendationRules.OnEvidence(needs with { SavedVerdict = GuardResult.Fixed, SavedVerdictBuild = "26220.7000" }).Single();
        Assert.StartsWith("Windows was updated", updated.Why);
        Assert.Empty(Ids(needs with { SavedVerdict = GuardResult.Unclear, SavedVerdictBuild = "26220.7344" })); // a verdict for this build
        Assert.Empty(Ids(needs with { TokenGuardOn = true }));
        Assert.Empty(Ids(needs with { LeakTestNow = LeakVerdict.Clean }));
        Assert.Empty(Ids(Quiet(Facts() with { TokenLeak = TokenLeakStatus.WorkedAroundAlready })));
    }

    [Fact]
    public void SignInOnlyWhenInstalled()
    {
        Assert.Equal([RecommendationId.StartAtSignIn], Ids(Quiet(Facts() with { SignIn = SignInState.NoTask })));
        Assert.Empty(Ids(Quiet(Facts() with { SignIn = SignInState.NoTask, InstalledInProgramFiles = false })));
    }

    /// <summary>
    /// A logon task that a switch of its own keeps from running when you sign in (turned off, by you or kept so when
    /// PoolWatch pointed it at its launcher; each of its sign-in triggers turned off; no sign-in trigger) is said as such,
    /// saying which, never as "PoolWatch starts when you sign in", and is not offered again: setting it up again is left to
    /// you, in Settings.
    /// </summary>
    [Theory]
    [InlineData(SignInState.TaskOff, "Your AI Dev Companion logon task is turned off, so AI Dev Companion does not start when you sign in. To turn it on, " +
                                     "tick Start AI Dev Companion when I sign in, in Settings.")]
    [InlineData(SignInState.TriggerOff, "The sign-in trigger of your AI Dev Companion logon task is turned off, so AI Dev Companion does not start when you sign in. " +
                                        "To turn it on, tick Start AI Dev Companion when I sign in, in Settings.")]
    [InlineData(SignInState.NoTrigger, "Your AI Dev Companion logon task has no sign-in trigger, so AI Dev Companion does not start when you sign in. To have it " +
                                       "start then, tick Start AI Dev Companion when I sign in, in Settings.")]
    public void ALogonTaskKeptOffIsSaidAsSuchAndNotOfferedAgain(SignInState state, string said)
    {
        var off = Quiet(Facts() with { SignIn = state });
        var row = Row(off, RecommendationId.StartAtSignIn);
        Assert.Equal(RecommendationState.Info, row.State);
        Assert.Equal(said, row.Why);
        Assert.Empty(Ids(off));
    }

    /// <summary>
    /// A logon task that is there but does not start AI Dev Companion for another reason (no highest privileges where they are
    /// needed), or may not (not read; asked about at each start), is offered: the offer says why, and that Turn on
    /// replaces it.
    /// </summary>
    [Theory]
    [InlineData(SignInState.NotHighest, "Your AI Dev Companion logon task runs without highest privileges, so it cannot start AI Dev Companion.")]
    [InlineData(SignInState.NotKnown, "The app could not read all of its logon task's settings.")]
    [InlineData(SignInState.NotSafe, "The app asks about its logon task at each start; its question says why.")]
    public void ALogonTaskThereForAnotherReasonIsOfferedSayingTurnOnReplacesIt(SignInState state, string why)
    {
        var there = Quiet(Facts() with { SignIn = state });
        var row = Row(there, RecommendationId.StartAtSignIn);
        Assert.Equal((RecommendationState.Offer, "Turn on"), (row.State, row.Button));
        Assert.Equal(why + " Turn on replaces it with one that starts the app when you sign in.", row.Why);
        Assert.Equal([RecommendationId.StartAtSignIn], Ids(there));
        Assert.Equal("So it watches from the moment you sign in, without asking for permission each time.",
            Row(Quiet(Facts() with { SignIn = SignInState.NoTask }), RecommendationId.StartAtSignIn).Why);
    }

    [Fact]
    public void ReportAnIncidentWithACause()
    {
        var i = Quiet() with { ReportableIncident = ("20261028-0712-Reff", @"C:\ProgramData\PoolWatch\incidents\20261028-0712-Reff", "Kernel pool grew 2.1 GB at 07:12; the likely cause is ChatGPT, with some evidence.") };
        var r = RecommendationRules.OnEvidence(i).Single();
        Assert.Equal(RecommendationId.ReportIncident, r.Id);
        Assert.Equal(RecommendationAction.ReportIssue, r.Action);
        Assert.Equal("20261028-0712-Reff", r.Subject);
        Assert.Equal("ReportIncident:20261028-0712-Reff", r.Key);
        Assert.StartsWith("Kernel pool grew 2.1 GB", r.Why);

        // Hiding it hides that incident only.
        var hidden = i with { Dismissed = new Dictionary<string, Moment> { [r.Key] = Clocks.At(Now.AddDays(-1)), ["ReportIncident:another"] = Clocks.At(Now) } };
        Assert.Empty(Ids(hidden));
        Assert.Single(Ids(i with { Dismissed = new Dictionary<string, Moment> { ["ReportIncident:another"] = Clocks.At(Now) } }));
    }

    [Fact]
    public void ReviewServicesOnTheirCostOrASaturation()
    {
        var costly = RecommendationRules.OnEvidence(Quiet() with { CostlyOptionalServices = ["Xbox Live Auth Manager", "Fax"] }).Single();
        Assert.Equal(RecommendationId.ReviewServices, costly.Id);
        Assert.Equal(RecommendationAction.OpenServices, costly.Action);
        Assert.StartsWith("Xbox Live Auth Manager and 1 more used", costly.Why);
        Assert.Equal([RecommendationId.ReviewServices], Ids(Quiet() with { SaturationOfferedTurnOffLast24h = true }));
    }

    private static EnvironmentFacts DevDrive(bool? trusted, bool? performanceMode = true, bool? realTime = true) => Facts() with
    {
        Volumes = [new(@"C:\", "NTFS", false, null), new(@"E:\", "ReFS", true, trusted)],
        DefenderRealTimeOn = realTime, DefenderPerformanceModeOn = performanceMode,
    };

    /// <summary>
    /// A ReFS drive whose Dev Drive state Windows did not give (null) is never counted as a Dev Drive: the Defender advice is
    /// not offered for it, whatever the evidence, the "Your PC" lines do not name it a Dev Drive, and neither do the
    /// incident report's System section and its bug report's Environment. The same drive that Windows says is a Dev Drive
    /// is, in each.
    /// </summary>
    [Fact]
    public void AVolumeNotKnownToBeADevDriveIsNeverCountedAsOne()
    {
        var unknown = Facts() with
        {
            Volumes = [new(@"C:\", "NTFS", false, null), new(@"E:\", "ReFS", null, null)], DefenderRealTimeOn = true, DefenderPerformanceModeOn = false,
            AiTools = [],
        };
        var known = unknown with { Volumes = [new(@"C:\", "NTFS", false, null), new(@"E:\", "ReFS", true, null)] };
        RecommendationInputs Busy(EnvironmentFacts f) => Quiet(f) with { FileSystemMetadataGrewLast24h = true, DefenderCoresAvg30Min = 0.5 };
        Assert.DoesNotContain(RecommendationId.DefenderDevDrive, Ids(Busy(unknown)));
        Assert.Contains(RecommendationId.DefenderDevDrive, Ids(Busy(known)));
        Assert.DoesNotContain(unknown.PlainLines(), l => l.Contains("Dev Drive", StringComparison.Ordinal));
        Assert.Contains("Dev Drive: E: (ReFS)", known.PlainLines());

        var notSaid = new VolumeInfo(@"E:\", "ReFS", "", null, "Fixed");
        var said = notSaid with { IsDevDrive = true };
        Assert.Equal(@"- Volume E:\ ReFS Fixed", PoolWatch.Core.Incidents.IncidentWriter.SystemVolume(notSaid));
        Assert.Equal(@"- Volume E:\ ReFS (Dev Drive) Fixed", PoolWatch.Core.Incidents.IncidentWriter.SystemVolume(said));
        Assert.Equal(@"- E:\ ReFS", PoolWatch.Core.Incidents.IncidentWriter.EnvironmentVolume(notSaid));
        Assert.Equal(@"- E:\ ReFS Dev Drive", PoolWatch.Core.Incidents.IncidentWriter.EnvironmentVolume(said));
    }

    [Fact]
    public void DefenderAdviceOnlyWithADevDriveDefenderSlowsAndEvidence()
    {
        var r = RecommendationRules.OnEvidence(Quiet(DevDrive(trusted: false)) with { FileSystemMetadataGrewLast24h = true }).Single();
        Assert.Equal(RecommendationId.DefenderDevDrive, r.Id);
        Assert.Equal(RecommendationAction.ShowInstructions, r.Action);
        Assert.Contains("fsutil devdrv trust E:", r.Instructions);
        Assert.StartsWith("File activity made the kernel pool grow in the last day", r.Why);

        // Performance mode off: every Dev Drive, and Defender's own processor time is evidence too.
        var busy = RecommendationRules.OnEvidence(Quiet(DevDrive(trusted: true, performanceMode: false)) with { DefenderCoresAvg30Min = 0.3 }).Single();
        Assert.Contains("fsutil devdrv query E:", busy.Instructions);
        Assert.StartsWith("Microsoft Defender was busy in the last half hour", busy.Why);

        // Either way the card claims only what performance mode does (Microsoft: it is no fix for Defender's own processor use).
        foreach (var why in new[] { r.Why, busy.Why })
        {
            Assert.Contains("so programs wait less", why);
            Assert.DoesNotContain("processor", why);
        }

        Assert.Empty(Ids(Quiet(DevDrive(trusted: true)) with { FileSystemMetadataGrewLast24h = true }));           // already fast
        Assert.Empty(Ids(Quiet(DevDrive(trusted: null)) with { FileSystemMetadataGrewLast24h = true }));           // not known: no advice
        Assert.Empty(Ids(Quiet(DevDrive(trusted: false, realTime: false)) with { FileSystemMetadataGrewLast24h = true }));
        Assert.Empty(Ids(Quiet(DevDrive(trusted: false, realTime: null)) with { FileSystemMetadataGrewLast24h = true }));
        Assert.Empty(Ids(Quiet(DevDrive(trusted: false)) with { DefenderCoresAvg30Min = 0.2 }));                    // no evidence
        Assert.Empty(Ids(Quiet(Facts() with { DefenderRealTimeOn = true, DefenderPerformanceModeOn = false }) with { FileSystemMetadataGrewLast24h = true }));
    }

    [Fact]
    public void TheChatGptShortcutNeedsAllFourFacts()
    {
        var all = Quiet(Facts() with { ChatGptInstalled = true }) with { ChatGptLauncherInstalled = true, ChatGptNamedInGrowth = true };
        var r = RecommendationRules.OnEvidence(all).Single();
        Assert.Equal(RecommendationId.ChatGptShortcut, r.Id);
        Assert.Equal("Create shortcut", r.Button);
        Assert.Equal("Start Codex without its shader cache", r.Title); // the app as setup, Settings and Active changes name it
        Assert.Contains("Some users found the Codex app uses less of the kernel pool when it starts without its GPU shader disk cache " +
                        "(found by Faarfarin on GitHub).", r.Why);
        Assert.Empty(Ids(all with { Facts = Facts() }));
        Assert.Empty(Ids(all with { ChatGptLauncherInstalled = false }));
        Assert.Empty(Ids(all with { ChatGptNamedInGrowth = false }));
        Assert.Empty(Ids(all with { ChatGptShortcutMade = true }));
    }

    /// <summary>Every suggestion at once: each rule's evidence is there.</summary>
    private static RecommendationInputs Everything() => Quiet(DevDrive(trusted: false) with
    {
        TokenLeak = TokenLeakStatus.NeedsTest, SignIn = SignInState.NoTask, ChatGptInstalled = true,
    }) with
    {
        AutoClearOn = false, TokenSpawnLast24h = true, FileSystemMetadataGrewLast24h = true, CostlyOptionalServices = ["Fax"],
        ReportableIncident = ("inc", "dir", "Kernel pool grew 1 GB."), ChatGptLauncherInstalled = true, ChatGptNamedInGrowth = true,
    };

    [Fact]
    public void AtMostThreeByPriority()
    {
        Assert.Equal(
        [
            RecommendationId.TokenLeakGuard, RecommendationId.HourlyCacheClear, RecommendationId.CheckTokenLeak, RecommendationId.StartAtSignIn,
            RecommendationId.ReportIncident, RecommendationId.ReviewServices, RecommendationId.DefenderDevDrive, RecommendationId.ChatGptShortcut,
        ], Ids(Everything()));
        Assert.Equal([RecommendationId.TokenLeakGuard, RecommendationId.HourlyCacheClear, RecommendationId.CheckTokenLeak], Ids(Everything(), 3));
        Assert.Equal(3, RecommendationRules.OnEvidence(Everything()).Count);
    }

    [Fact]
    public void AHiddenSuggestionStaysHiddenForThirtyDays()
    {
        var hidden = Everything() with { Dismissed = new Dictionary<string, Moment> { ["TokenLeakGuard"] = Clocks.At(Now.AddDays(-29)) } };
        Assert.Equal([RecommendationId.HourlyCacheClear, RecommendationId.CheckTokenLeak, RecommendationId.StartAtSignIn], Ids(hidden, 3));
        var back = Everything() with { Dismissed = new Dictionary<string, Moment> { ["TokenLeakGuard"] = Clocks.At(Now.AddDays(-31)) } };
        Assert.Equal(RecommendationId.TokenLeakGuard, RecommendationRules.OnEvidence(back)[0].Id);
        Assert.True(RecommendationRules.Hidden(hidden.Dismissed, "TokenLeakGuard", Clocks.At(Now).Ms));
        Assert.False(RecommendationRules.Hidden(hidden.Dismissed, "TokenLeakGuard", Clocks.At(Now.AddDays(2)).Ms));
    }

    [Fact]
    public void AHiddenSuggestionsThirtyDaysAreTimedOnTheForwardClock()
    {
        // Hidden at the forward clock's 0, the system clock at Now. 29 days on by the forward clock, with the system clock
        // set forward 40 days more, it is still hidden; 31 days on, with the clock set back 40 days, it is offered again.
        var hiddenAt = new Dictionary<string, Moment> { ["TokenLeakGuard"] = new(Now, 0) };
        static long Days(int d) => d * 86_400_000L;
        var ahead = Everything() with { Dismissed = hiddenAt, NowUtc = Now.AddDays(69), NowMs = Days(29) };
        Assert.DoesNotContain(RecommendationId.TokenLeakGuard, Ids(ahead));
        Assert.DoesNotContain(RecommendationRules.Current(ahead), r => r.Id == RecommendationId.TokenLeakGuard);
        var back = Everything() with { Dismissed = hiddenAt, NowUtc = Now.AddDays(-9), NowMs = Days(31) };
        Assert.Equal(RecommendationId.TokenLeakGuard, RecommendationRules.OnEvidence(back)[0].Id);
        Assert.Equal(RecommendationId.TokenLeakGuard, RecommendationRules.Current(back)[0].Id);
    }

    // ------------------------------------------------------------------ plain words

    /// <summary>Every text the rules can produce: each suggestion, and the guide's rows in every token-leak state.</summary>
    private static IEnumerable<Recommendation> AllTexts()
    {
        var long1 = new string('x', 300);
        foreach (var r in RecommendationRules.OnEvidence(Everything() with
                 {
                     CostlyOptionalServices = [string.Join(" ", Enumerable.Repeat("Very long service name", 10)), "Fax"],
                     ReportableIncident = ("inc", "dir", string.Join(" ", Enumerable.Repeat("Kernel pool grew a lot", 20))),
                 }, max: 100)) yield return r;
        foreach (var r in RecommendationRules.OnEvidence(Everything() with { TokenSpawnLast24h = false, LeakTestNow = LeakVerdict.Leak, FileSystemMetadataGrewLast24h = false, DefenderCoresAvg30Min = 1, CostlyOptionalServices = [], SaturationOfferedTurnOffLast24h = true }, max: 100)) yield return r;
        foreach (var r in RecommendationRules.OnEvidence(Quiet(Facts() with { OwnClearTasks = ["t"], TokenLeak = TokenLeakStatus.NeedsTest }) with { SavedVerdictBuild = "1" }, max: 100)) yield return r;
        foreach (int links in new[] { 1, 2, 1000 })
            foreach (var r in RecommendationRules.OnEvidence(Quiet() with { AppDataLinksToFix = links }, max: 100)) yield return r;
        foreach (var status in Enum.GetValues<TokenLeakStatus>())
            foreach (var r in RecommendationRules.FirstRun(Quiet(Facts() with
                     {
                         TokenLeak = status, OptionalServicesRunning = 1, OptionalServiceExamples = [long1, long1], SignIn = status == TokenLeakStatus.Clean ? SignInState.Starts : SignInState.NoTask,
                         InstalledInProgramFiles = status != TokenLeakStatus.Unknown, OwnClearTasks = status == TokenLeakStatus.Leaks ? ["t"] : [],
                     }) with { AutoClearOn = status == TokenLeakStatus.NotAffected, TokenGuardOn = status == TokenLeakStatus.WorkedAroundAlready })) yield return r;
        foreach (var verdict in Enum.GetValues<LeakVerdict>())
            foreach (var r in RecommendationRules.FirstRun(Quiet(Facts() with { TokenLeak = TokenLeakStatus.NeedsTest }) with { LeakTestNow = verdict })) yield return r;
        foreach (var state in Enum.GetValues<SignInState>())
            foreach (bool installed in new[] { true, false })
            {
                var i = Quiet(Facts() with { SignIn = state, InstalledInProgramFiles = installed });
                foreach (var r in RecommendationRules.FirstRun(i).Concat(RecommendationRules.OnEvidence(i, max: 100))) yield return r;
            }
    }

    /// <summary>A camelCase word ("autoClear"), a setting-like name ("AutoClearEnabled"), the CI check of the UI test.</summary>
    private static readonly Regex CamelCase = new(@"\b[a-z]+[A-Z][A-Za-z]*\b");
    private static readonly Regex SettingLike = new(@"\b[A-Z][a-z]+(?:[A-Z][a-z]+)+(Enabled|Hours|Gb|Minutes)\b");
    /// <summary>"the kernel pool" is the one name users see; any other pool ("paged pool", "pool tag") is jargon.</summary>
    private static readonly Regex PoolJargon = new(@"(?<!\bkernel )\bpool\b", RegexOptions.IgnoreCase);

    [Fact]
    public void EveryTextIsShortAndPlain()
    {
        var settingNames = typeof(Settings).GetProperties().Select(p => p.Name).Where(n => n.Length > 6).ToList();
        Assert.Matches(PoolJargon, "Paged pool grew"); // the check itself: it still stops every other pool
        Assert.DoesNotMatch(PoolJargon, "Kernel pool grew, and so did the kernel pool");
        var all = AllTexts().ToList();
        Assert.True(all.Count >= 25, $"{all.Count} texts");
        Assert.Equal(Enum.GetValues<RecommendationId>().Length, all.Select(r => r.Id).Distinct().Count()); // every id is covered
        foreach (var r in all)
        {
            Assert.True(r.Title.Length <= RecommendationRules.MaxTitle, $"title too long: {r.Title}");
            Assert.True(r.Why.Length <= RecommendationRules.MaxWhy, $"why too long ({r.Why.Length}): {r.Why}");
            Assert.True(r.Button.Length <= RecommendationRules.MaxButton, $"button too long: {r.Button}");
            Assert.Equal(r.State == RecommendationState.Offer, r.Button.Length > 0);
            foreach (var text in new[] { r.Title, r.Why, r.Button })
            {
                Assert.False(CamelCase.IsMatch(text), $"camelCase in: {text}");
                Assert.False(SettingLike.IsMatch(text), $"setting name in: {text}");
                Assert.DoesNotContain(settingNames, n => text.Contains(n, StringComparison.Ordinal));
                Assert.DoesNotContain("!", text);
                Assert.False(PoolJargon.IsMatch(text), $"pool jargon in: {text}");
            }
        }
    }

    // ------------------------------------------------------------------ what the Simple view shows after setup

    [Fact]
    public void TheSimpleViewOffersOnlyWhatShowedAfterSetup()
    {
        // Every offer's evidence at once: the Simple view keeps the guard, the clear setup left for later and the report;
        // starting at sign-in, the check, the services, Defender and the Codex shortcut belong to setup (and its Services tab).
        Assert.Equal([RecommendationId.TokenLeakGuard, RecommendationId.HourlyCacheClear, RecommendationId.ReportIncident],
            RecommendationRules.Current(Everything()).Select(r => r.Id));
        Assert.Equal(RecommendationRules.ShownLater, new HashSet<RecommendationId>
            { RecommendationId.TokenLeakGuard, RecommendationId.HourlyCacheClear, RecommendationId.ReportIncident, RecommendationId.FixAppDataLinks });
        // Your own clear task is setup's to replace: then no hourly clear is offered either (the two never both run).
        Assert.Empty(RecommendationRules.Current(Quiet(Facts() with { OwnClearTasks = [@"\Empty standby"] }) with { AutoClearOn = false }));
        // A hidden one stays hidden for 30 days here too.
        var hidden = Everything() with { Dismissed = new Dictionary<string, Moment> { ["TokenLeakGuard"] = Clocks.At(Now.AddDays(-1)) } };
        Assert.Equal([RecommendationId.HourlyCacheClear, RecommendationId.ReportIncident], RecommendationRules.Current(hidden).Select(r => r.Id));
    }

    [Fact]
    public void EveryOfferOfTheGuardEndsWithWhatYouWillNotice()
    {
        // However the leak showed, the offer says the trade-off (the Simple view's card adds the rest: how long it lasts and
        // how to undo it).
        foreach (var i in new[] { Quiet() with { TokenSpawnLast24h = true }, Quiet() with { LeakTestNow = LeakVerdict.Leak }, Quiet() with { TokenLeakSeen = true } })
            Assert.EndsWith("With it on, any app may bring its window to the front.", RecommendationRules.Current(i).Single().Why);
    }
}
