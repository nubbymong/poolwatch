using PoolWatch.Core;
using PoolWatch.Core.Incidents;

namespace PoolWatch.Tests;

/// <summary>
/// The settings files the Windows CI scenarios run with (<c>ci/*.json</c>, read with <c>--config</c>). Several traces are
/// off by default (the on-alert trace, its Kernel-File part, the CPU trace), so a scenario that asserts on one of them must
/// turn it on in its config. These tests load the real files the way <c>--config</c> does and ask the capture governor what
/// each scenario's trace will record, so a missing setting fails here in seconds instead of in a long end-to-end run.
/// </summary>
public sealed class CiConfigTests
{
    private static Settings Config(string name)
    {
        string path = Path.Combine(CiFolder(), name);
        Assert.True(File.Exists(path), $"{path} is missing");
        return Settings.Load(path, explicitConfig: true);
    }

    /// <summary>The checkout's ci folder: the test runs from bin/&lt;config&gt;/&lt;tfm&gt;/ inside it, under the folder holding PoolWatch.slnx.</summary>
    private static string CiFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "PoolWatch.slnx"))) return Path.Combine(dir.FullName, "ci");
        throw new InvalidOperationException("PoolWatch.slnx not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void TheUiTestRunsWithTheEndToEndScenariosThresholdsAndTheHourlyClear()
    {
        // ci/m4-ui.ps1: the Simple view's line shows a schedule and Active changes lists a setting; the rest is as in m2-config.json.
        // The hourly clear comes with its urgent clear, as on a new install: a --config file that does not name it reads
        // it off, so the file names it (Settings' box and the Active changes row show it on).
        var ui = Config("ui-config.json");
        Assert.True(ui.AutoClearEnabled);
        Assert.Equal(1, ui.AutoClearEveryHours);
        Assert.True(ui.AutoClearUrgent);
        var m2 = Config("m2-config.json");
        m2.AutoClearEnabled = true;
        m2.AutoClearEveryHours = 1;
        m2.AutoClearUrgent = true;
        // The UI test is the run at the default record mode (it checks Reports only writes no day's files); the scenarios
        // that read the day's files record them.
        Assert.Equal((RecordMode.ReportsOnly, RecordMode.Detailed), (ui.RecordMode, m2.RecordMode));
        m2.RecordMode = RecordMode.ReportsOnly;
        Assert.Equal(m2.ToJson(), ui.ToJson());
    }

    /// <summary>
    /// The runs that judge PoolWatch's own cost (the soak, the agentic-load check, the overhead check) judge the worst
    /// case, Detailed recording, so the day's files and the spawn-storm folders are measured too. The soak and the
    /// overhead check measure them against the 5 MB an hour. The agentic-load check measures them against its 20 MB
    /// an hour regression limit. The churn soak's config only records the day: no script in ci and no workflow reads
    /// that config, so nothing in the repository judges a churn soak. Every run that reads the day's files (the
    /// end-to-end and diagnostics scenarios, the headless check) records them. The default, Reports only, writes none
    /// of them, so a config that forgets it would leave those checks without their files. The two scripts that ran
    /// without a config file pass the one that chooses only that.
    /// </summary>
    [Fact]
    public void TheCostAndScenarioRunsRecordTheDayAndTheUiTestRunsAtTheDefault()
    {
        foreach (string name in new[] { "soak-config.json", "soak-agentic-config.json", "soak-churn-config.json", "detailed-config.json", "m2-config.json", "m3-config.json", "diag-config.json" })
            Assert.True(Config(name).RecordMode == RecordMode.Detailed, $"{name} does not choose Detailed recording");
        Assert.Equal(RecordMode.ReportsOnly, Config("ui-config.json").RecordMode);
        // detailed-config.json is every default but that (and no update check, as every CI run).
        var detailed = Config("detailed-config.json");
        var defaults = new Settings { SettingsVersion = Settings.CurrentSettingsVersion, RecordMode = RecordMode.Detailed,
            CheckForUpdates = false, CheckForKnowledgeUpdates = false };
        defaults.Normalize();
        Assert.Equal(defaults.ToJson(), detailed.ToJson());
        foreach (string script in new[] { "overhead.ps1", "m1-headless.ps1" })
            Assert.Contains("'--config', \"$PSScriptRoot\\detailed-config.json\"", File.ReadAllText(Path.Combine(CiFolder(), script)));
        Assert.Equal(RecordMode.ReportsOnly, new Settings().RecordMode); // the control: Reports only by default
    }

    /// <summary>
    /// The scenarios' short windows are within the settings' ranges, so their configs load as written: half a minute
    /// without a rise before an incident closes, and of a quiet cause before its incident is held, a release measured
    /// over one minute, an incident open ten minutes at most, and the CSV files checked every 10 seconds.
    /// </summary>
    [Fact]
    public void TheScenariosShortWindowsLoadAsTheirConfigsWriteThem()
    {
        foreach (string name in new[] { "m2-config.json", "m3-config.json", "ui-config.json" })
        {
            var s = Config(name);
            Assert.Equal((0.5, 0.5, 1.0, 10.0), (s.RetentionMinutes, s.IncidentQuietMinutes, s.ReleaseWindowMinutes, s.IncidentMaxMinutes));
            Assert.Equal((10.0, 10.0), (s.TagCsvIntervalSeconds, s.ProcessCsvIntervalSeconds));
        }
        var diag = Config("diag-config.json");
        Assert.Equal((0.5, 10.0, 10.0, 10.0), (diag.IncidentQuietMinutes, diag.IncidentMaxMinutes, diag.TagCsvIntervalSeconds, diag.ProcessCsvIntervalSeconds));
    }

    [Fact]
    public void CiConfigurationsDisableReleaseAndKnowledgeChecks()
    {
        // The update check is on by default; from shared runner addresses it would hit GitHub's rate limit, and in the soak
        // it would be a cost a user's PC has once a day, not once a run.
        var configs = Directory.GetFiles(CiFolder(), "*-config.json");
        Assert.True(configs.Length >= 5, string.Join(", ", configs));
        Assert.All(configs, path =>
        {
            var settings = Settings.Load(path, explicitConfig: true);
            Assert.False(settings.CheckForUpdates, path);
            Assert.False(settings.CheckForKnowledgeUpdates, path);
        });
        Assert.True(new Settings().CheckForUpdates); // the control: on by default
    }

    [Fact]
    public void TheCaptureScenarioTracesPoolEventsAndKernelFileOnAnAlert()
    {
        // ci/m2-e2e.ps1 (capture) asserts both the pool events and Leaker.exe's file opens from the on-alert trace.
        var s = Config("m3-config.json");
        Assert.True(s.CaptureOnAlert);
        var scope = CaptureGovernor.ScopeFor(CaptureSource.PoolAlert, s);
        Assert.True(scope.PoolEvents);
        Assert.True(scope.KernelFile);
    }

    [Fact]
    public void TheDiagnosticsScenariosRecordTheCpuTrace()
    {
        // ci/diag-e2e.ps1: "lag" asserts the lag trip's CPU trace, "clearcache" the CPU part of Capture now.
        var s = Config("diag-config.json");
        Assert.True(CaptureGovernor.ScopeFor(CaptureSource.LagTrip, s).Cpu);
        Assert.True(CaptureGovernor.ScopeFor(CaptureSource.Manual, s).Cpu);
    }

    [Fact]
    public void TheAgenticLoadCheckRunsAsTheSoakDoesWithAGrowthRuleItsLoadsReach()
    {
        // ci/agentic-soak.ps1: the soak's shortened windows (each full before the judged window at 15 min) and its CPU trace
        // off; a 10-minute rule of 6 MB (its File-handle and file loads grow tens of MB) beside the default hour rule, so
        // growth incidents open; nothing else changed from the soak's settings.
        var s = Config("soak-agentic-config.json");
        var soak = Config("soak-config.json");
        Assert.Equal((soak.RawHistoryMinutes, soak.ShortLivedKeepMinutes, soak.IncidentEventKeepMinutes), (s.RawHistoryMinutes, s.ShortLivedKeepMinutes, s.IncidentEventKeepMinutes));
        Assert.False(s.CpuTraceEnabled);
        Assert.False(s.CaptureOnAlert);
        Assert.Equal([new GrowthRule(10, 6 * Settings.MB), new GrowthRule(60, 1024 * Settings.MB)], s.GrowthRules);
        soak.GrowthRules = s.GrowthRules;
        Assert.Equal(soak.ToJson(), s.ToJson());
    }
}
