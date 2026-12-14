using System.Text;
using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.AppTests;

public sealed class StorageDiscoveryTests
{
    private static readonly DateOnly Clue = new(2025, 10, 3);

    [Fact]
    public async Task EnvironmentUsesOnlyVolumeAndLinuxFactsAndDoesNotGuessExt4()
    {
        var reads = new Reads
        {
            Drives = [new("E:", "Example volume", "ReFS")],
            Linux = [new("Example Linux", 2), new("Example Legacy", 7)]
        };
        var result = await Discovery(reads).ReadEnvironmentAsync(default);
        Assert.Equal(new DriveFact("E:", "Example volume", "ReFS"), Assert.Single(result.Drives));
        Assert.Equal(new LinuxFact("Example Linux", "WSL 2", "Unknown"), result.Linux[0]);
        Assert.Equal(new LinuxFact("Example Legacy", "Unknown", "Unknown"), result.Linux[1]);
        Assert.Equal(0, reads.InstallQueries);
        Assert.False(result.Partial);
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
        Assert.Empty((await Discovery(reads).ReadInstallationsAsync(default)).Rows);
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
    public async Task AStalledReadReturnsAvailableFactsAndDoesNotStartAnotherWorker()
    {
        var available = new DriveFact("E:", "Available", "ReFS");
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var reads = new Reads
        {
            DriveSource = () => BeforeStall()
        };
        IEnumerable<DriveFact> BeforeStall()
        {
            yield return available;
            stalled.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
        }

        var gate = new StorageDiscoveryGate();
        var first = Discovery(reads, gate, TimeSpan.FromSeconds(2)).ReadEnvironmentAsync(default);
        try
        {
            await stalled.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var secondReads = new Reads();
            var second = await Discovery(secondReads, gate).ReadInstallationsAsync(default);
            Assert.True(second.Partial);
            Assert.Equal(0, secondReads.InstallQueries);
            var result = await first.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(result.Partial);
            Assert.Equal(available, Assert.Single(result.Drives));
        }
        finally
        {
            release.Set();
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
        var discovery = new WindowsStorageDiscovery(reads, () => null, new StorageDiscoveryGate(), TimeSpan.FromSeconds(5));
        var result = await discovery.ReadInstallationsAsync(default);
        Assert.True(result.Partial);
        Assert.Empty(result.Rows);
        Assert.Equal(0, reads.InstallQueries);
    }

    private static WindowsStorageDiscovery Discovery(Reads reads, StorageDiscoveryGate? gate = null, TimeSpan? timeout = null) =>
        new(reads, () => StorageInstallationCatalogue.LoadDeployed(), gate ?? new StorageDiscoveryGate(), timeout ?? TimeSpan.FromSeconds(5));

    private sealed class Reads : IStorageDiscoveryReads
    {
        private readonly Dictionary<string, StorageDiscoveryFile> _files = new(StringComparer.OrdinalIgnoreCase);
        public DriveFact[] Drives = [];
        public LinuxRegistration[] Linux = [];
        public UninstallRegistration[] Uninstall = [];
        public PackagedRegistration[] Packages = [];
        public string[] Prefixes = [];
        public string? Profile;
        public string? LocalAppData;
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

        public IEnumerable<UninstallRegistration> UninstallEntries(StorageDiscoveryBudget budget)
        {
            InstallQueries++;
            return Uninstall;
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

        public string? KnownFolder(string key) => key switch
        {
            "userProfile" => Profile,
            "localAppData" => LocalAppData,
            _ => null
        };

        public StorageDiscoveryFile? FileAt(string path, StorageDiscoveryBudget budget, int maxBytes = 0)
        {
            FileQueries.Add(path);
            return _files.GetValueOrDefault(path);
        }

        public void Manifest(string prefix, string identity, string contents) =>
            _files[prefix + "\\node_modules\\" + identity.Replace('/', '\\') + "\\package.json"] = new(Clue, Encoding.UTF8.GetBytes(contents));

        public void File(string path) => _files[path] = new(Clue);
    }
}
