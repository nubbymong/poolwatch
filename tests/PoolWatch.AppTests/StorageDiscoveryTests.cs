using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.AppTests;

public sealed class StorageDiscoveryTests
{
    private static StorageInstallationCatalogue Catalogue => StorageInstallationCatalogue.LoadDeployed(new StorageDiscoveryBudget(default))!;
    private static readonly DateOnly Clue = new(2025, 10, 3);

    [Fact]
    public async Task EnvironmentUsesOnlyVolumeAndLinuxFactsAndDoesNotGuessExt4()
    {
        var reads = new Reads
        {
            Drives = [new("E:", "Example volume", "ReFS")],
            Linux = [new("Example Linux", 2), new("Example Legacy", 7)],
            WindowsDirectory = @"E:\Windows"
        };
        var result = await Discovery(reads).ReadEnvironmentAsync(default);
        Assert.Equal(new DriveFact("E:", "Example volume", "ReFS"), Assert.Single(result.Drives));
        Assert.Equal("E:", result.VerifiedWindowsDrive);
        Assert.Equal(Catalogue.Revision, result.ObservationRevision);
        Assert.Equal(new LinuxFact("Example Linux", "WSL 2", "Unknown"), result.Linux[0]);
        Assert.Equal(new LinuxFact("Example Legacy", "Unknown", "Unknown"), result.Linux[1]);
        Assert.Equal(0, reads.InstallQueries);
        Assert.False(result.Partial);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(@"F:\Windows", null)]
    [InlineData(@"\\example\volume\Windows", null)]
    [InlineData(@"e:\Windows", "E:")]
    public async Task CurrentWindowsIdentityRequiresAMatchingObservedDrive(string? windowsDirectory, string? expected)
    {
        var reads = new Reads { Drives = [new("E:", "", "NTFS")], WindowsDirectory = windowsDirectory };
        var result = await Discovery(reads).ReadEnvironmentAsync(default);
        Assert.Equal(expected, result.VerifiedWindowsDrive);
        Assert.Equal("", Assert.Single(result.Drives).Label);
    }

    [Fact]
    public async Task ANewCatalogueVariantIsDetectedAndCanBeReviewed()
    {
        string deployed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath));
        var document = JsonNode.Parse(deployed)!;
        document["variants"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"v31","brand":"Example","product":"Example Tool","label":"Command line"}
            """));
        document["rules"]!.AsArray().Add(JsonNode.Parse("""
            {"kind":"globalPackage","variant":"v31","identity":"example-tool","method":"npm","command":"example-tool",
             "sources":["https://example.invalid/install"]}
            """));
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
        var reads = new Reads { Prefixes = [@"E:\Global"] };
        reads.Manifest(@"E:\Global", "example-tool", """{"name":"example-tool","bin":"main.js"}""");
        reads.File(@"E:\Global\node_modules\example-tool\main.js");
        reads.Manifest(@"E:\Global", "@openai/codex", """{"name":"@openai/codex","bin":{"codex":"main.js"}}""");
        reads.File(@"E:\Global\node_modules\@openai\codex\main.js");
        var discovery = new WindowsStorageDiscovery(reads, _ => catalogue, new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var result = await discovery.ReadInstallationsAsync(default);
        var newRow = Assert.Single(result.Rows, row => row.VariantId == "v31");
        Assert.Equal("Example Tool", newRow.Product);
        Assert.Equal(MethodEvidence.Likely, newRow.Confidence);

        var state = new StorageBaseline
        {
            Step = StorageStep.AgentCheck,
            Environment = await discovery.ReadEnvironmentAsync(default),
            Inventory = result,
            Usage = new() { ["v04"] = ToolUse.InUse, ["v31"] = ToolUse.InUse },
            Agent = AgentChoice.Codex
        };
        Assert.Contains("Example Tool", StorageReview.BuildPrompt(StorageReview.Consent(state, true)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-12-14.01")]
    [InlineData("2026-12-14.0")]
    [InlineData("2026-02-30.1")]
    [InlineData("2026-12-14.1x")]
    public void ARevisionMustBeARealDateAndAPositiveCanonicalSequence(string revision)
    {
        string deployed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath));
        var document = JsonNode.Parse(deployed)!;
        document["revision"] = revision;
        Assert.Null(StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
    }

    [Fact]
    public async Task MoreThanFortyHistoricalVariantsDoNotAddAnySourceQueries()
    {
        string path = Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath);
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        for (int i = 100; i <= 150; i++)
        {
            document["variants"]!.AsArray().Add(JsonNode.Parse($$$"""
                {"id":"v{{{i}}}","brand":"Example","product":"Example Tool {{{i}}}","label":"Command line"}
                """));
            document["rules"]!.AsArray().Add(JsonNode.Parse($$$"""
                {"kind":"nativeTarget","variant":"v{{{i}}}","identity":"localAppData","method":"Unknown",
                 "target":"ExampleTool{{{i}}}\\example.exe","retired":true,"sources":["https://example.invalid/install"]}
                """));
        }
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
        Assert.Equal("Example Tool 100", catalogue.Knowledge.Variant("v100")!.Product);
        var baselineReads = new Reads { LocalAppData = @"F:\ExampleLocal" };
        var historyReads = new Reads { LocalAppData = baselineReads.LocalAppData };
        await Discovery(baselineReads).ReadInstallationsAsync(default);
        var withHistory = new WindowsStorageDiscovery(historyReads, _ => catalogue, new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        await withHistory.ReadInstallationsAsync(default);

        Assert.Equal(baselineReads.InstallQueries, historyReads.InstallQueries);
        Assert.Equal(baselineReads.FileQueries.ToArray(), historyReads.FileQueries.ToArray());
    }

    [Fact]
    public async Task RetiredRulesKeepHistoryWithoutQueryingTheirSources()
    {
        var document = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath)))!;
        foreach (var rule in document["rules"]!.AsArray()) rule!["retired"] = true;
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));

        var reads = new Reads();
        var discovery = new WindowsStorageDiscovery(reads, _ => catalogue, new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var result = await discovery.ReadInstallationsAsync(default);

        Assert.Empty(result.Rows);
        Assert.False(result.Partial);
        Assert.Equal(0, reads.InstallQueries);
        Assert.Empty(reads.FileQueries);
    }

    [Theory]
    [InlineData(64, false)]
    [InlineData(192, true)]
    public async Task AFirmManifestLimitCanBeRaisedForOneKnownPackage(int limitKiB, bool detected)
    {
        var path = Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath);
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        var rule = document["rules"]!.AsArray().Single(item => (string?)item!["identity"] == "@openai/codex")!;
        rule["manifestKiB"] = limitKiB;
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));

        const string prefix = @"E:\LargeNpm";
        var reads = new Reads { Prefixes = [prefix] };
        reads.Manifest(prefix, "@openai/codex", """{"name":"@openai/codex","bin":{"codex":"main.js"}}""" + new string(' ', 155 * 1024));
        reads.File(prefix + @"\node_modules\@openai\codex\main.js");
        var discovery = new WindowsStorageDiscovery(reads, _ => catalogue, new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var result = await discovery.ReadInstallationsAsync(default);

        Assert.Equal(detected, result.Rows.Any(row => row.VariantId == "v04"));
        Assert.Equal(!detected, result.Partial);
    }

    [Fact]
    public async Task ANewCatalogueCanConservativelyDowngradeTheMethodForANewRead()
    {
        string path = Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath);
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        document["revision"] = "2099-01-01.1";
        var rule = document["rules"]!.AsArray().Single(item => (string?)item!["identity"] == "@openai/codex")!;
        rule["method"] = "Unknown";
        var updated = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
        var original = Assert.IsType<StorageInstallationCatalogue>(StorageInstallationCatalogue.Parse(File.ReadAllBytes(path)));
        Assert.True(original.IsCompatibleSuccessor(updated));

        const string prefix = @"E:\ExampleGlobal";
        var reads = new Reads { Prefixes = [prefix] };
        reads.Manifest(prefix, "@openai/codex", """{"name":"@openai/codex","bin":{"codex":"main.js"}}""");
        reads.File(prefix + @"\node_modules\@openai\codex\main.js");
        var discovery = new WindowsStorageDiscovery(reads, _ => updated, new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var copy = Assert.Single((await discovery.ReadInstallationsAsync(default)).Rows);
        Assert.Equal(("v04", "Codex", "Unknown", MethodEvidence.Unknown), (copy.VariantId, copy.Product, copy.Method, copy.Confidence));
        Assert.Contains(new TimelineFact("GlobalPackage", null), copy.Evidence);
    }

    [Fact]
    public async Task ManifestIdentityAndInstalledTargetAreBothRequired()
    {
        var reads = new Reads { Prefixes = [@"E:\ExampleGlobal"] };
        reads.Manifest(@"E:\ExampleGlobal", "@openai/codex", """{"name":"@openai/codex-helper","bin":{"codex":"bin/codex.js"}}""");
        reads.Manifest(@"E:\ExampleGlobal", "@github/copilot", """{"name":"@github/copilot","bin":{"copilot":"index.js"}}""");
        reads.File(@"E:\ExampleGlobal\node_modules\@openai\codex\bin\codex.js");
        var result = await Discovery(reads).ReadInstallationsAsync(default);
        Assert.Empty(result.Rows);
        Assert.False(result.Partial);
        Assert.Equal(0, reads.EnvironmentQueries);
    }

    [Fact]
    public async Task PackageShapeYieldsLikelyNpmAndEachDistinctLocationGetsItsOwnId()
    {
        var reads = new Reads { Prefixes = [@"f:\Global", @"E:\Other", @"F:\Global\"] };
        foreach (string prefix in reads.Prefixes.Take(2))
        {
            reads.Manifest(prefix, "@openai/codex", """{"name":"@openai/codex","bin":{"codex":"bin/codex.js"}}""");
            reads.File(prefix + @"\node_modules\@openai\codex\bin\codex.js");
        }

        var discovery = Discovery(reads);
        var result = await discovery.ReadInstallationsAsync(default);
        Assert.Equal(new[] { "E:", "F:" }, result.Rows.Select(row => row.Drive));
        Assert.Equal(new[] { "i001", "i002" }, result.Rows.Select(row => row.Id));
        Assert.All(result.Rows, row =>
        {
            Assert.Equal("v04", row.VariantId);
            Assert.Equal("Codex", row.Product);
            Assert.Equal("npm", row.Method);
            Assert.Equal(MethodEvidence.Likely, row.Confidence);
            Assert.Contains(new TimelineFact("GlobalPackage", null), row.Evidence);
            Assert.Contains(new TimelineFact("TargetCreated", Clue), row.Evidence);
        });
        reads.Prefixes = [@"F:\Global", @"E:\Other"];
        var repeat = await discovery.ReadInstallationsAsync(default);
        Assert.Equal(result.Rows.Select(row => (row.Id, row.Drive)), repeat.Rows.Select(row => (row.Id, row.Drive)));
    }

    [Fact]
    public async Task RegisteredCodexFamilyNeedsTheChatGptTargetAndCannotTellHowItWasAcquired()
    {
        const string good = @"F:\Apps\Example-ChatGPT";
        const string old = @"E:\Apps\Example-OldCodex";
        var reads = new Reads
        {
            Packages =
            [
                new("OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0", good, Clue),
                new("OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0", old),
                new("OpenAI.Codex_1.0.0.0_x64__unverified123", old)
            ]
        };
        reads.File(good + @"\app\ChatGPT.exe");
        reads.File(old + @"\app\Codex.exe");
        var row = Assert.Single((await Discovery(reads).ReadInstallationsAsync(default)).Rows);
        Assert.Equal("v01", row.VariantId);
        Assert.Equal("ChatGPT", row.Product);
        Assert.Equal("Unknown", row.Method);
        Assert.Equal(MethodEvidence.Unknown, row.Confidence);
        Assert.Equal("F:", row.Drive);
        Assert.Contains(new TimelineFact("WindowsPackage", null), row.Evidence);
        Assert.Contains(new TimelineFact("PackageDate", Clue), row.Evidence);
    }

    [Fact]
    public async Task UninstallRecordNeedsExactPublisherVariantAndTargetAcrossRegistryViews()
    {
        const string ide = @"E:\Example\IDE";
        const string other = @"F:\Example\Unknown";
        var reads = new Reads
        {
            Uninstall =
            [
                new("Antigravity IDE", "Google LLC", ide, "20251003"),
                new("Antigravity IDE", "Google LLC", ide.ToUpperInvariant(), "20251003"),
                new("Antigravity", "Google LLC", other, null),
                new("Antigravity IDE", "Example publisher", other, null),
                new("Antigravity IDE", "Google LLC", @"F:\Example\Missing", null)
            ]
        };
        reads.File(ide + @"\Antigravity IDE.exe");
        reads.File(other + @"\Antigravity IDE.exe");
        var row = Assert.Single((await Discovery(reads).ReadInstallationsAsync(default)).Rows);
        Assert.Equal("v12", row.VariantId);
        Assert.Equal("Unknown", row.Method);
        Assert.Contains(new TimelineFact("WindowsEntry", null), row.Evidence);
        Assert.Contains(new TimelineFact("RegistrationDate", Clue), row.Evidence);
    }

    [Fact]
    public async Task NativeClaudeAndCodexAreSeparateFromTheNpmCopies()
    {
        var reads = new Reads { Profile = @"F:\ExampleProfile", LocalAppData = @"F:\ExampleProfile\AppData\Local",
            Prefixes = [@"E:\ExampleGlobal"] };
        reads.File(@"F:\ExampleProfile\.local\bin\claude.exe");
        reads.File(@"F:\ExampleProfile\AppData\Local\Programs\OpenAI\Codex\bin\codex.exe");
        reads.Manifest(@"E:\ExampleGlobal", "@anthropic-ai/claude-code",
            """{"name":"@anthropic-ai/claude-code","bin":{"claude":"cli.js"}}""");
        reads.File(@"E:\ExampleGlobal\node_modules\@anthropic-ai\claude-code\cli.js");

        var rows = (await Discovery(reads).ReadInstallationsAsync(default)).Rows;
        Assert.Contains(rows, r => r.VariantId == "v04" && r.Drive == "F:" && r.Method == "Unknown");
        var claude = rows.Where(r => r.VariantId == "v06").ToArray();
        Assert.Equal(new[] { "npm", "Unknown" }, claude.Select(r => r.Method));
        Assert.DoesNotContain(claude.Single(r => r.Method == "Unknown").Evidence, f => f.Kind == "GlobalPackage");
    }

    [Theory]
    [InlineData(@"\\example.invalid\share\npm")]
    [InlineData(@"\\?\C:\Redirected")]
    [InlineData(@"E:Relative")]
    [InlineData(@"E:\Existing\..\Elsewhere")]
    [InlineData(@"E:\Folder\file:stream")]
    [InlineData(@"E:\Folder\NUL.json")]
    public async Task UnsafePathSyntaxIsNeverGivenToTheFileSource(string prefix)
    {
        var reads = new Reads { Prefixes = [prefix] };
        var result = await Discovery(reads).ReadInstallationsAsync(default);
        Assert.Empty(result.Rows);
        Assert.True(result.Partial);
        Assert.DoesNotContain(reads.FileQueries, path => path.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(@"\\example.invalid\Example Share\npm")]
    [InlineData(@"E:\Example%Profile\npm")]
    [InlineData("E:\\Example\u200cProfile\\npm")]
    public async Task ARejectedNpmPrefixReportsPartialAndKeepsCopiesFromOtherPrefixes(string rejected)
    {
        const string available = @"F:\ExampleGlobal";
        var reads = new Reads
        {
            Profile = @"E:\ExampleProfile",
            LocalAppData = @"E:\ExampleProfile\AppData\Local",
            Prefixes = [rejected, available]
        };
        reads.Manifest(available, "@openai/codex", """{"name":"@openai/codex","bin":{"codex":"main.js"}}""");
        reads.File(available + @"\node_modules\@openai\codex\main.js");

        var result = await Discovery(reads).ReadInstallationsAsync(default);

        Assert.True(result.Partial);
        Assert.Equal("v04", Assert.Single(result.Rows).VariantId);
        Assert.DoesNotContain(reads.FileQueries, path => path.StartsWith(rejected, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"\\example.invalid\Redirected Profile")]
    public async Task AnUnavailableKnownFolderMakesTheInventoryPartial(string? folder)
    {
        var result = await Discovery(new Reads { LocalAppData = folder }).ReadInstallationsAsync(default);

        Assert.Empty(result.Rows);
        Assert.True(result.Partial);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecognizedWindowsRegistrationWithAnUnsupportedLocationMakesTheInventoryPartial(bool packaged)
    {
        const string location = @"\\example.invalid\Apps";
        var reads = new Reads();
        if (packaged)
            reads.Packages = [new("OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0", location)];
        else
            reads.Uninstall = [new("Antigravity IDE", "Google LLC", location, null)];

        var result = await Discovery(reads).ReadInstallationsAsync(default);

        Assert.Empty(result.Rows);
        Assert.True(result.Partial);
        Assert.DoesNotContain(reads.FileQueries, path => path.StartsWith(location, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(@"%aPpDaTa%\npm-global", Environment.SpecialFolder.ApplicationData, @"E:\Example d'Étude\Roaming", @"E:\Example d'Étude\Roaming\npm-global")]
    [InlineData(@"%LOCALAPPDATA%\npm-global", Environment.SpecialFolder.LocalApplicationData, @"E:\ExampleLocal", @"E:\ExampleLocal\npm-global")]
    [InlineData(@"%USERPROFILE%", Environment.SpecialFolder.UserProfile, @"E:\", @"E:\")]
    public void NpmRegistryExpansionUsesOnlyKnownFolders(string value, Environment.SpecialFolder folder, string path, string expected)
    {
        var budget = new StorageDiscoveryBudget(default);
        var prefix = WindowsStorageDiscoveryReads.ResolveNpmPrefix(value, expandable: true,
            id => id == folder ? path : throw new InvalidOperationException("Unexpected known folder"), budget);

        Assert.Equal(expected, prefix);
        Assert.False(budget.Partial);
    }

    [Theory]
    [InlineData(@"%APPDATA%\npm-global", false, @"E:\Example")]
    [InlineData(@"%APPDATA%\npm-global", true, @"\\example.invalid\Redirected Roaming")]
    [InlineData(@"%TEMP%\npm-global", true, @"E:\Example")]
    [InlineData(@"%USERPROFILE%\..\ExampleElsewhere", true, @"E:\Example")]
    [InlineData(@"%USERPROFILE%\%APPDATA%", true, @"E:\Example")]
    [InlineData(@"%USERPROFILE%\npm-global", true, null)]
    [InlineData(null, false, null)]
    public void AnUnsupportedNpmRegistryValueIsPartial(string? value, bool expandable, string? folder)
    {
        var budget = new StorageDiscoveryBudget(default);

        Assert.Null(WindowsStorageDiscoveryReads.ResolveNpmPrefix(value, expandable, _ => folder, budget));
        Assert.True(budget.Partial);
    }

    [Fact]
    public async Task DiscoveryStopsBeforeReadingSourcesWhenTheInteractiveAccountCannotBeVerified()
    {
        var reads = new Reads
        {
            Linux = [new("Example distro", 2)],
            Packages = [new("OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0", @"E:\ExampleApp")]
        };
        reads.File(@"E:\ExampleApp\app\ChatGPT.exe");
        var discovery = Discovery(reads, isInteractiveAccount: () => false);

        var environment = await discovery.ReadEnvironmentAsync(default);
        var inventory = await discovery.ReadInstallationsAsync(default);

        Assert.True(environment.Partial);
        Assert.True(inventory.Partial);
        Assert.Empty(environment.Linux);
        Assert.Empty(inventory.Rows);
        Assert.Equal(0, reads.EnvironmentQueries);
        Assert.Equal(0, reads.InstallQueries);
        Assert.Empty(reads.FileQueries);
    }

    [Fact]
    public async Task ConflictingManifestFieldsAndTargetsOutsideThePackageAreRejected()
    {
        var reads = new Reads { Prefixes = [@"E:\Global"] };
        reads.Manifest(@"E:\Global", "@openai/codex",
            """{"name":"@openai/codex","name":"other","bin":{"codex":"bin/codex.js"}}""");
        reads.Manifest(@"E:\Global", "@anthropic-ai/claude-code",
            """{"name":"@anthropic-ai/claude-code","bin":{"claude":"../cli.js"}}""");
        reads.File(@"E:\Global\node_modules\@openai\codex\bin\codex.js");
        reads.File(@"E:\Global\node_modules\@anthropic-ai\cli.js");
        Assert.Empty((await Discovery(reads).ReadInstallationsAsync(default)).Rows);
    }

    [Fact]
    public async Task MalformedManifestIsPartialAndKeepsValidCopiesFromOtherPrefixes()
    {
        var reads = new Reads { Prefixes = [@"E:\BadGlobal", @"F:\GoodGlobal"] };
        reads.Manifest(@"E:\BadGlobal", "@openai/codex", """{"name":"\uD800","bin":{"codex":"bin/codex.js"}}""");
        reads.File(@"E:\BadGlobal\node_modules\@openai\codex\bin\codex.js");
        reads.Manifest(@"F:\GoodGlobal", "@openai/codex", """{"name":"@openai/codex","bin":{"codex":"bin/codex.js"}}""");
        reads.File(@"F:\GoodGlobal\node_modules\@openai\codex\bin\codex.js");

        var result = await Discovery(reads).ReadInstallationsAsync(default);
        Assert.True(result.Partial);
        Assert.Equal("F:", Assert.Single(result.Rows).Drive);
    }

    [Fact]
    public async Task AStalledReadReturnsAvailableFactsAndDoesNotStartAnotherWorker()
    {
        var available = new DriveFact("E:", "Available", "ReFS");
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var reads = new Reads { DriveSource = BeforeStall };
        IEnumerable<DriveFact> BeforeStall()
        {
            yield return available;
            stalled.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            stopped.TrySetResult();
        }

        var gate = new StorageDiscoveryGate();
        var first = Discovery(reads, gate, TimeSpan.FromSeconds(2)).ReadEnvironmentAsync(default);
        try
        {
            await stalled.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var result = await first.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(result.Partial);
            Assert.Equal(available, Assert.Single(result.Drives));

            var secondReads = new Reads();
            var second = await Discovery(secondReads, gate).ReadInstallationsAsync(default);
            Assert.True(second.Partial);
            Assert.Equal(0, secondReads.InstallQueries);
        }
        finally
        {
            release.Set();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }
    }

    [Fact]
    public async Task AlreadyCancelledReadDoesNotTouchTheSource()
    {
        var reads = new Reads();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Discovery(reads).ReadEnvironmentAsync(new CancellationToken(canceled: true)));
        Assert.Equal(0, reads.EnvironmentQueries);
    }

    [Fact]
    public async Task MissingCatalogueIsPartialAndDoesNotQueryInstallationSources()
    {
        var reads = new Reads();
        var discovery = new WindowsStorageDiscovery(reads, _ => null, new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var result = await discovery.ReadInstallationsAsync(default);
        Assert.True(result.Partial);
        Assert.Empty(result.Rows);
        Assert.Equal(0, reads.InstallQueries);
    }

    [Theory]
    [InlineData(AgentChoice.Codex)]
    [InlineData(AgentChoice.ClaudeCode)]
    public async Task DeployedCatalogueBuildsAMethodOnlyPromptForBothEligibleAgents(AgentChoice agent)
    {
        const string prefix = @"E:\Private example prefix";
        const string desktop = @"F:\Private example package";
        var reads = new Reads
        {
            Drives = [new("F:", "Private example drive", "NTFS")],
            Linux = [new("Private example distro", 2)],
            Packages = [new("Claude_1.0.0.0_x64__pzs8sxrjxfjjc", desktop)],
            Prefixes = [prefix],
            Profile = @"F:\Private example profile"
        };
        reads.Manifest(prefix, "@openai/codex", """{"name":"@openai/codex","bin":{"codex":"bin/codex.js"}}""");
        reads.File(prefix + @"\node_modules\@openai\codex\bin\codex.js");
        reads.File(desktop + @"\app\Claude.exe");
        reads.File(reads.Profile + @"\.local\bin\claude.exe");
        var discovery = new WindowsStorageDiscovery(reads, StorageInstallationCatalogue.LoadDeployed,
            new StorageDiscoveryGate(), TimeSpan.FromSeconds(8));
        var inventory = await discovery.ReadInstallationsAsync(default);
        var baseline = new StorageBaseline
        {
            Step = StorageStep.AgentCheck,
            Environment = await discovery.ReadEnvironmentAsync(default),
            Inventory = inventory,
            Usage = new() { ["v04"] = ToolUse.InUse, ["v06"] = ToolUse.InUse },
            Agent = agent
        };
        Assert.False(inventory.Partial);
        Assert.Equal(Catalogue.Revision, inventory.ObservationRevision);
        Assert.True(StorageReview.Eligible(baseline, agent));
        var approved = StorageReview.Consent(baseline, true);
        Assert.True(approved.PlanConfirmed);

        string prompt = StorageReview.BuildPrompt(approved);
        Assert.DoesNotContain("Private example", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("E:", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("F:", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("InUse", prompt, StringComparison.Ordinal);
        using var payload = System.Text.Json.JsonDocument.Parse(prompt[(prompt.LastIndexOf("\n\n", StringComparison.Ordinal) + 2)..]);
        var items = payload.RootElement.GetProperty("installations").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Codex", "Claude", "Claude Code" }, items.Select(i => i.GetProperty("product").GetString()));
        Assert.Equal(new[] { "npm", "Unknown", "Unknown" }, items.Select(i => i.GetProperty("method").GetString()));
        var evidence = Assert.Single(items[0].GetProperty("evidence").EnumerateArray());
        Assert.Equal("GlobalPackage", evidence.GetProperty("kind").GetString());
        Assert.Equal("kind", Assert.Single(evidence.EnumerateObject()).Name);
        Assert.Empty(items[1].GetProperty("evidence").EnumerateArray());
        Assert.Empty(items[2].GetProperty("evidence").EnumerateArray());
        Assert.DoesNotContain("2025-10-03", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopilotAndBothPublishedOpenCodeNamesUseTheirOwnManifestTargets()
    {
        var reads = new Reads { Prefixes = [@"E:\Global"] };
        reads.Manifest(@"E:\Global", "@github/copilot", """{"name":"@github/copilot","bin":{"copilot":"index.js"}}""");
        reads.Manifest(@"E:\Global", "@opencode/cli", """{"name":"@opencode/cli","bin":{"opencode":"bin/opencode.exe"}}""");
        reads.Manifest(@"E:\Global", "opencode-ai", """{"name":"opencode-ai","bin":{"opencode":"./bin/opencode"}}""");
        reads.File(@"E:\Global\node_modules\@github\copilot\index.js");
        reads.File(@"E:\Global\node_modules\@opencode\cli\bin\opencode.exe");
        reads.File(@"E:\Global\node_modules\opencode-ai\bin\opencode");
        var result = await Discovery(reads).ReadInstallationsAsync(default);
        Assert.Equal(new[] { "v07", "v09", "v09" }, result.Rows.Select(row => row.VariantId));
        Assert.All(result.Rows, row => Assert.Equal(MethodEvidence.Likely, row.Confidence));
    }

    [Fact]
    public async Task OpenCodeDesktopTargetsStaySeparateFromNpmAndIgnoreTheBundledCli()
    {
        const string prefix = @"D:\ExampleGlobal";
        var reads = new Reads { Prefixes = [prefix] };
        string current = reads.LocalAppData + @"\Programs\@opencodedesktop";
        string legacy = reads.LocalAppData + @"\Programs\@opencode-aidesktop";
        string bundled = current + @"\resources\opencode-cli.exe";
        reads.File(current + @"\OpenCode.exe");
        reads.File(legacy + @"\OpenCode.exe");
        reads.File(bundled);
        reads.Manifest(prefix, "opencode-ai", """{"name":"opencode-ai","bin":{"opencode":"./bin/opencode"}}""");
        reads.File(prefix + @"\node_modules\opencode-ai\bin\opencode");

        var result = await Discovery(reads).ReadInstallationsAsync(default);

        Assert.False(result.Partial);
        Assert.Equal(["v09", "v22", "v22"], result.Rows.Select(row => row.VariantId));
        var cli = Assert.Single(result.Rows, row => row.VariantId == "v09");
        Assert.Equal("npm", cli.Method);
        Assert.Equal(MethodEvidence.Likely, cli.Confidence);
        Assert.All(result.Rows.Where(row => row.VariantId == "v22"), row =>
        {
            Assert.Equal("Desktop app", row.Variant);
            Assert.Equal("Unknown", row.Method);
            Assert.Equal(MethodEvidence.Unknown, row.Confidence);
            Assert.Equal(new TimelineFact("TargetCreated", Clue), Assert.Single(row.Evidence));
        });
        Assert.DoesNotContain(bundled, reads.FileQueries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AntigravityTopLevelTargetsStayDistinctWithoutGuessingAnInstaller(bool ideHasRegistryEntry)
    {
        var reads = new Reads();
        string ide = reads.LocalAppData + @"\Programs\Antigravity IDE";
        reads.File(ide + @"\Antigravity IDE.exe");
        reads.File(reads.LocalAppData + @"\agy\bin\agy.exe");
        reads.File(reads.LocalAppData + @"\Programs\Antigravity\Antigravity.exe");
        if (ideHasRegistryEntry)
            reads.Uninstall = [new("Antigravity IDE", "Google LLC", ide, "20251003")];

        var result = await Discovery(reads).ReadInstallationsAsync(default);

        Assert.False(result.Partial);
        Assert.Equal(["v12", "v23", "v24"], result.Rows.Select(row => row.VariantId));
        Assert.Equal(["IDE", "Command line", "App or earlier IDE"], result.Rows.Select(row => row.Variant));
        Assert.All(result.Rows, row =>
        {
            Assert.Equal("Antigravity", row.Product);
            Assert.Equal("Unknown", row.Method);
            Assert.Equal(MethodEvidence.Unknown, row.Confidence);
            Assert.Contains(new TimelineFact("TargetCreated", Clue), row.Evidence);
            Assert.DoesNotContain(row.Evidence, fact => fact.Kind is "WindowsPackage" or "GlobalPackage");
        });
        Assert.Equal(ideHasRegistryEntry, result.Rows[0].Evidence.Any(fact => fact.Kind == "WindowsEntry"));
    }

    [Fact]
    public void CatalogueRejectsInvalidFormatUnsafeRuleAndUnsourcedEvidence()
    {
        string deployed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath));
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(deployed)));
        Assert.Contains(catalogue.Variants, row => (row.Brand, row.Product, row.Id) == ("OpenAI", "Codex", "v04"));
        Assert.Contains(catalogue.Rules, row => (row.Variant, row.Method) == ("v04", "npm"));

        string[] invalid =
        [
            deployed.Replace("\"format\": 1", "\"format\": 9", StringComparison.Ordinal),
            deployed.Replace("\"format\": 1", "\"format\": 1, \"format\": 1", StringComparison.Ordinal),
            deployed.Replace("\"method\": \"Unknown\"", "\"method\": \"Microsoft Store\"", StringComparison.Ordinal),
            deployed.Replace("app\\\\ChatGPT.exe", "..\\\\ChatGPT.exe", StringComparison.Ordinal),
            deployed.Replace("\"product\": \"Codex\"", "\"product\": \"Example:/Path\"", StringComparison.Ordinal),
            deployed.Replace("https://", "http://", StringComparison.Ordinal)
        ];
        foreach (string text in invalid) Assert.Null(StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(text)));
        Assert.Null(StorageInstallationCatalogue.Parse(new byte[StorageInstallationCatalogue.MaxBytes + 1]));
    }

    [Theory]
    [InlineData(@"\Device\HarddiskVolume3", true)]
    [InlineData(@"\Device\Mup\example.invalid\share", false)]
    [InlineData(@"\??\E:\Example", false)]
    [InlineData(@"\Device\HarddiskVolume3\Example", false)]
    [InlineData(@"\Device\CdRom0", false)]
    public void TheFileReaderOnlyOpensAnExactLocalVolumeDevice(string target, bool expected) =>
        Assert.Equal(expected, StorageDiscoveryDisk.IsVolumeDevice(target));

    [Theory]
    [InlineData(@"\Device\Mup\example.invalid\share", 4u)]
    [InlineData(@"\??\E:\Example", 3u)]
    [InlineData(@"\Device\HarddiskVolume3", 2u)]
    [InlineData(null, 1u)]
    public void ExactFileReadsReportUnsupportedDrivesAsPartial(string? mapping, uint driveType)
    {
        var budget = new StorageDiscoveryBudget(default);

        Assert.Null(StorageDiscoveryDisk.FileAt(@"F:\Example\app.exe", budget, 0, _ => mapping, _ => driveType));
        Assert.True(budget.Partial);
    }

    [Fact]
    public void ExactFileReadsReportAnOverlongPathAsPartial()
    {
        string folder = new('a', 250);
        string path = $@"F:\{folder}\{folder}\ExampleApplication\app.exe";
        var budget = new StorageDiscoveryBudget(default);

        Assert.Null(StorageDiscoveryDisk.FileAt(path, budget, 0));
        Assert.True(budget.Partial);
    }

    [Fact]
    public void ExactFileReadsRefuseIntermediateJunctionsAndOversizedContents()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "storage-discovery-" + Guid.NewGuid().ToString("N"))).FullName;
        string link = Path.Combine(root, "linked");
        try
        {
            string real = Directory.CreateDirectory(Path.Combine(root, "Example d'Étude")).FullName;
            string file = Path.Combine(real, "package.json");
            File.WriteAllBytes(file, [1, 2, 3]);
            var good = new StorageDiscoveryBudget(default);
            Assert.Equal(new byte[] { 1, 2, 3 }, StorageDiscoveryDisk.FileAt(file, good, 3)?.Content);
            Assert.False(good.Partial);

            Links.Junction(link, real);
            var redirected = new StorageDiscoveryBudget(default);
            Assert.Null(StorageDiscoveryDisk.FileAt(Path.Combine(link, "package.json"), redirected, 3));
            Assert.True(redirected.Partial);
            var tooSmall = new StorageDiscoveryBudget(default);
            Assert.Null(StorageDiscoveryDisk.FileAt(file, tooSmall, 2));
            Assert.True(tooSmall.Partial);
        }
        finally
        {
            if (Links.DeleteLinkOnly(link)) Directory.Delete(root, recursive: true);
        }
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task ARegisteredPackagedLayoutIsDetectedFromItsExactFileInTheTestFolder()
    {
        const string package = "OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0";
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "storage-package-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string location = Path.Combine(root, "WindowsApps", package);
            string app = Directory.CreateDirectory(Path.Combine(location, "app")).FullName;
            var reads = new Reads { Packages = [new(package, location, Clue)], DiskFixture = location };

            var missing = await Discovery(reads).ReadInstallationsAsync(default);
            Assert.Empty(missing.Rows);
            Assert.False(missing.Partial);

            File.WriteAllBytes(Path.Combine(app, "ChatGPT.exe"), [1]);
            var present = await Discovery(reads).ReadInstallationsAsync(default);
            Assert.Equal("v01", Assert.Single(present.Rows).VariantId);
            Assert.False(present.Partial);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task InventoryStopsAtTheSupportedCopyCountAndReturnsPartial()
    {
        var reads = new Reads
        {
            Uninstall = Enumerable.Range(1, 33).Select(i =>
                new UninstallRegistration("Antigravity IDE", "Google LLC", $@"E:\Example{i:00}", null)).ToArray()
        };
        foreach (var entry in reads.Uninstall)
            reads.File(entry.Location + @"\Antigravity IDE.exe");

        var inventory = await Discovery(reads).ReadInstallationsAsync(default);
        Assert.True(inventory.Partial);
        Assert.Equal(32, inventory.Rows.Length);
        Assert.Equal("i001", inventory.Rows[0].Id);
        Assert.Equal("i032", inventory.Rows[^1].Id);
    }

    [Fact]
    public async Task ConflictingRegistrationDatesDoNotHideTheCopyOrItsOtherEvidence()
    {
        const string location = @"E:\Example IDE";
        var reads = new Reads
        {
            Uninstall =
            [
                new("Antigravity IDE", "Google LLC", location, "20250930"),
                new("Antigravity IDE", "Google LLC", location, "20251003")
            ]
        };
        reads.File(location + @"\Antigravity IDE.exe");

        var row = Assert.Single((await Discovery(reads).ReadInstallationsAsync(default)).Rows);
        Assert.DoesNotContain(row.Evidence, fact => fact.Kind == "RegistrationDate");
        Assert.Contains(new TimelineFact("WindowsEntry", null), row.Evidence);
        Assert.Contains(new TimelineFact("TargetCreated", Clue), row.Evidence);
    }

    [Fact]
    public void RegistryRootsHaveTheExpectedMachineViewOrCurrentUserHive()
    {
        const string uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        const string native = @"\REGISTRY\MACHINE\Software\Microsoft\Windows\CurrentVersion\Uninstall";
        const string redirected = @"\REGISTRY\MACHINE\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        Assert.True(WindowsStorageDiscoveryReads.IsExpectedRegistryRoot(native, RegistryHive.LocalMachine,
            RegistryView.Registry64, uninstall, null, is64BitWindows: true));
        Assert.True(WindowsStorageDiscoveryReads.IsExpectedRegistryRoot(redirected, RegistryHive.LocalMachine,
            RegistryView.Registry32, uninstall, null, is64BitWindows: true));
        Assert.False(WindowsStorageDiscoveryReads.IsExpectedRegistryRoot(native, RegistryHive.LocalMachine,
            RegistryView.Registry32, uninstall, null, is64BitWindows: true));
        Assert.True(WindowsStorageDiscoveryReads.IsExpectedRegistryRoot(native, RegistryHive.LocalMachine,
            RegistryView.Registry32, uninstall, null, is64BitWindows: false));

        const string account = "ExampleAccount";
        const string repository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        const string classes = @"\REGISTRY\USER\ExampleAccount_Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        Assert.True(WindowsStorageDiscoveryReads.IsExpectedRegistryRoot(classes, RegistryHive.CurrentUser,
            RegistryView.Registry64, repository, account, is64BitWindows: true));
        Assert.False(WindowsStorageDiscoveryReads.IsExpectedRegistryRoot(classes, RegistryHive.CurrentUser,
            RegistryView.Registry64, repository, "OtherExampleAccount", is64BitWindows: true));
        Assert.False(WindowsStorageDiscoveryReads.IsExpectedRegistryRoot(classes, RegistryHive.CurrentUser,
            RegistryView.Registry64, "Environment", account, is64BitWindows: true));
    }

    private static WindowsStorageDiscovery Discovery(Reads reads, StorageDiscoveryGate? gate = null, TimeSpan? timeout = null,
        Func<bool>? isInteractiveAccount = null) =>
        new(reads, _ => StorageInstallationCatalogue.Parse(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath))), gate ?? new StorageDiscoveryGate(),
            timeout ?? TimeSpan.FromSeconds(5), isInteractiveAccount);

    private sealed class Reads : IStorageDiscoveryReads
    {
        private readonly Dictionary<string, StorageDiscoveryFile> _files = new(StringComparer.OrdinalIgnoreCase);
        public DriveFact[] Drives = [];
        public string? WindowsDirectory { get; init; }
        public LinuxRegistration[] Linux = [];
        public UninstallRegistration[] Uninstall = [];
        public PackagedRegistration[] Packages = [];
        public string[] Prefixes = [];
        public string? Profile = @"E:\ExampleProfile";
        public string? LocalAppData = @"E:\ExampleProfile\AppData\Local";
        public string? DiskFixture;
        public Func<IEnumerable<DriveFact>>? DriveSource;
        public int EnvironmentQueries;
        public int InstallQueries;
        public List<string> FileQueries { get; } = [];

        public IEnumerable<DriveFact> FixedDrives(StorageDiscoveryBudget budget)
        {
            EnvironmentQueries++;
            return DriveSource?.Invoke() ?? Drives;
        }

        public IEnumerable<LinuxRegistration> WslRegistrations(StorageDiscoveryBudget budget)
        {
            EnvironmentQueries++;
            return Linux;
        }

        public IEnumerable<UninstallRegistration> UninstallEntries(IReadOnlySet<string> selectedNames, StorageDiscoveryBudget budget)
        {
            InstallQueries++;
            return Uninstall.Where(entry => selectedNames.Contains(entry.Name));
        }

        public IEnumerable<PackagedRegistration> RegisteredPackages(string family, StorageDiscoveryBudget budget)
        {
            InstallQueries++;
            return Packages.Where(p => p.FullName.StartsWith(family.Split('_')[0] + "_", StringComparison.OrdinalIgnoreCase));
        }

        public IEnumerable<string> NpmPrefixes(StorageDiscoveryBudget budget)
        {
            InstallQueries++;
            return Prefixes;
        }

        public string? KnownFolder(string key)
        {
            InstallQueries++;
            return key switch
            {
                "userProfile" => Profile,
                "localAppData" => LocalAppData,
                _ => null
            };
        }

        public StorageDiscoveryFile? FileAt(string path, StorageDiscoveryBudget budget, int maxBytes = 0)
        {
            FileQueries.Add(path);
            if (DiskFixture is { } root && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                return StorageDiscoveryDisk.FileAt(path, budget, maxBytes);
            var file = _files.GetValueOrDefault(path);
            if (file?.Content is { } bytes && bytes.Length > maxBytes)
            {
                budget.Incomplete();
                return null;
            }
            return file;
        }

        public void Manifest(string prefix, string identity, string contents) =>
            _files[prefix + "\\node_modules\\" + identity.Replace('/', '\\') + "\\package.json"] = new(Clue, Encoding.UTF8.GetBytes(contents));

        public void File(string path) => _files[path] = new(Clue);
    }
}
