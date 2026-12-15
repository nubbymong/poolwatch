using PoolWatch.Core.Model;
using PoolWatch.Core.Services;
using PoolWatch.Core.Setup;
using PoolWatch.Core.TokenGuard;
using PoolWatch.Analysis;
using PoolWatch.Engine.Changes;
using PoolWatch.Ui;

namespace PoolWatch.AppTests;

public sealed class OverviewFactsTests
{
    private static readonly DateTime When = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void MissingSamplesAndLedgerNeverClaimAQuietSystem()
    {
        var facts = OverviewReader.Build(new(), null, advanced: false, nowUtc: When);

        Assert.Contains("Measuring", facts.Memory.Reading);
        Assert.Contains("30 minutes", facts.Processes.Detail);
        Assert.Contains("Waiting", facts.Services.Reading);
        Assert.Null(facts.Attention);
        Assert.Contains("Reading", facts.Recent);
        Assert.Null(facts.Memory.Usage);
        Assert.Null(facts.Processes.Usage);
    }

    [Fact]
    public void MemoryShowsTheOpenAlertAndOnlyAdvancedAddsPrecision()
    {
        var signals = new OverviewSignals
        {
            Ram = new RamNow(41L << 30, 3L << 30, 64L << 30),
            PoolBytes = 2L << 30,
            MemoryAlert = "Non-paged pool is high",
            AutoClear = "Automatic cache clear on",
            TokenProtection = "Token protection active",
        };

        var simple = OverviewReader.Build(signals, null, advanced: false, nowUtc: When);
        var advanced = OverviewReader.Build(signals, null, advanced: true, nowUtc: When);

        Assert.Contains("41", simple.Memory.Reading);
        Assert.Contains("64", simple.Memory.Reading);
        Assert.Equal(41.0 / 64, simple.Memory.Usage);
        Assert.Contains("cache clear on", simple.Memory.Guard);
        Assert.Contains("protection active", simple.Memory.Guard);
        Assert.Equal(signals.MemoryAlert, simple.Attention);
        Assert.Null(simple.Memory.Extra);
        Assert.Contains("2", advanced.Memory.Extra);
        Assert.Equal(simple.Memory, advanced.Memory with { Extra = null });
    }

    [Fact]
    public void BackgroundActivityRequiresEvidenceForAQuietWindow()
    {
        var knownBusy = new HeavyProcess(new ProcessKey(100, 1), "Example.exe", 0.75, 0, TimeSpan.FromMinutes(30));
        var pending = OverviewReader.Build(new() { CpuFraction = 0.125 }, null, advanced: false, nowUtc: When);
        var measured = OverviewReader.Build(new() { CpuFraction = 0.125, HasProcessWindow = true }, null, advanced: false, nowUtc: When);
        var busy = OverviewReader.Build(new() { CpuFraction = 0.125, HasProcessWindow = true, BusyProcesses = [knownBusy] }, null, advanced: true, nowUtc: When);

        Assert.Contains("30 minutes", pending.Processes.Detail);
        Assert.Contains("No sustained", measured.Processes.Detail);
        Assert.Contains("1 busy", busy.Processes.Detail);
        Assert.Equal(0.125, busy.Processes.Usage);
        Assert.Contains("0.75", busy.Processes.Extra);
        Assert.Contains("confirmation", busy.Processes.Guard);
    }

    [Fact]
    public void InvalidUsageValuesDoNotShowAMeterOrAnImpossibleReading()
    {
        var signals = new OverviewSignals { Ram = new RamNow(100, 0, 0), CpuFraction = double.NaN };
        var facts = OverviewReader.Build(signals, null, advanced: false, nowUtc: When);
        Assert.Null(facts.Memory.Usage);
        Assert.Null(facts.Processes.Usage);
        Assert.Contains("Measuring", facts.Memory.Reading);
        Assert.Contains("Measuring", facts.Processes.Reading);
    }

    [Fact]
    public void ServiceBreakdownUsesTheCountOfEachKind()
    {
        var changes = new OverviewChanges(4, 1, 1, 2, false, null);
        var facts = OverviewReader.Build(new(), changes, advanced: true, nowUtc: When);
        Assert.Equal("1 service · 1 startup app · 2 tasks", facts.Services.Extra);
    }

    [Fact]
    public void ProcessActivityRecoversAfterSleepIndependentlyOfRawPoolRetention()
    {
        const long minute = 60_000;
        var history = Core.History.History.ForInterval(60, rawMinutes: 5);
        void Observe(int i) => history.Add(new Sample(When.AddMinutes(i), default, [], []) { TickMs = i * minute });
        for (int i = 0; i <= 30; i++) Observe(i);
        Assert.True(ActivityWindow.Of(history, 30 * minute, minute).Ready);
        Assert.False(ActivityWindow.Of(history, 50 * minute, minute).Ready);
        Observe(50);
        Assert.False(ActivityWindow.Of(history, 50 * minute, minute).HasPair);
        Assert.False(ActivityWindow.Of(history, 50 * minute, minute).Ready);
        Observe(51);
        Assert.True(ActivityWindow.Of(history, 51 * minute, minute).HasPair);
        Assert.False(ActivityWindow.Of(history, 51 * minute, minute).Ready);
    }

    [Fact]
    public void AResumedSampleAloneCannotEstablishASteadyPool()
    {
        const long minute = 60_000;
        long[] stamps = Enumerable.Range(0, 11).Select(i => minute * i).ToArray();
        Assert.True(OverviewReader.HasPoolWindow(stamps, minute));
        Assert.False(OverviewReader.HasPoolWindow([..stamps, 30 * minute], minute));
        Assert.False(OverviewReader.HasPoolWindow(stamps[5..], minute));
        var shortHistory = OverviewReader.Build(new() { PoolBytes = 1L << 30, ShortHistory = true }, null, false, When);
        Assert.Contains("1.0 GB", shortHistory.Memory.Detail);
        Assert.DoesNotContain("Building", shortHistory.Memory.Detail);
    }

    [Fact]
    public void ConfirmedLeakAndLostProtectionTakePriorityOverACachedActiveStatus()
    {
        Assert.True(OverviewReader.TokenStatus(true, true, false, 0, true, null, null, null).Alert);
        Assert.True(OverviewReader.TokenStatus(false, false, false, null, false, null, LeakVerdict.Leak, null).Alert);
        Assert.True(OverviewReader.TokenStatus(false, false, false, null, false, null, null, TokenLeakStatus.Leaks).Alert);
        Assert.False(OverviewReader.TokenStatus(false, false, false, null, false, null, LeakVerdict.Clean, null).Alert);
        Assert.False(OverviewReader.TokenStatus(false, false, false, null, false, null, null, null).Alert);
    }

    [Fact]
    public void EmptyProcessListDescribesTheSameMeasurementWindowAsOverview()
    {
        var filter = new TaskFilter(Processes: true);
        Assert.Contains("Building", TaskRows.Empty(filter, 0, true, null, processReady: false)!.Value.Title);
        Assert.Contains("No sustained", TaskRows.Empty(filter, 0, true, null, processReady: true)!.Value.Title);
        Assert.Null(TaskRows.Empty(filter, 1, true, null, processReady: false));
    }

    [Fact]
    public void AnUnreadSourceIsNotAnActiveChangeOrEvidenceOfZeroChanges()
    {
        var change = new ActiveChange("example-task", ChangeKind.ScheduledTask, When, @"C:\Example\private", true, null);
        var unread = new ActiveChange("unread:services", ChangeKind.Service, null, "read failed", false, null);
        var changes = OverviewChanges.From([change, unread]);

        var facts = OverviewReader.Build(new() { ProfileWaiting = true }, changes, advanced: true, nowUtc: When);

        Assert.Equal(1, changes.Count);
        Assert.Null(changes.BadgeCount);
        Assert.Contains("incomplete", facts.Services.Detail);
        Assert.Contains("pending", facts.Services.Guard);
        Assert.Contains("scheduled task", facts.Recent);
        Assert.DoesNotContain("private", facts.Recent);
    }

    [Fact]
    public void BadgeAndActivityDoNotClaimAnEmptyHistoryWhenAnInputWasUnavailable()
    {
        var unknown = OverviewChanges.From([new("unread:settings", ChangeKind.AutoClear, null, "read failed", false, null)]);
        Assert.Null(unknown.BadgeCount);
        Assert.Null(OverviewChanges.Unavailable.BadgeCount);
        Assert.Equal(0, OverviewChanges.From([]).BadgeCount);
        Assert.Equal(1, OverviewChanges.From([new("x", ChangeKind.Service, When, "Example", true, null)]).BadgeCount);
        Assert.Contains("unavailable", OverviewReader.Build(new(), unknown, false, When).Recent);
        Assert.Contains("Reading", OverviewReader.Build(new(), null, false, When).Recent);
    }

    [Fact]
    public void AFailedLedgerReadIsUnavailableRatherThanPending()
    {
        var facts = OverviewReader.Build(new(), OverviewChanges.Unavailable, advanced: false, nowUtc: When);

        Assert.Contains("unavailable", facts.Services.Reading);
        Assert.DoesNotContain("0 recorded", facts.Services.Reading);
    }

    [Fact]
    public void RecentPicksTheLatestTimestampedEvidence()
    {
        var changes = OverviewChanges.From([new("example-service", ChangeKind.Service, When, "Example", true, null)]);
        var signals = new OverviewSignals
        {
            LastIncident = (When.AddMinutes(1), "Memory incident opened"),
            LastClear = (When.AddMinutes(2), "Last clear freed 1 GB of pool"),
        };

        var local = When.AddMinutes(2).ToLocalTime();
        Assert.Equal($"Last clear freed 1 GB of pool · {local:t}",
            OverviewReader.Build(signals, changes, advanced: false, nowUtc: When.AddMinutes(3)).Recent);
        Assert.Equal($"Last clear freed 1 GB of pool · {local:g}",
            OverviewReader.Build(signals, changes, advanced: false, nowUtc: When.AddDays(2)).Recent);
    }
}
