using System.Text;
using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.AppTests;

public sealed class StorageCatalogueCoverageTests
{
    private static readonly DateOnly Clue = new(2025, 10, 3);

    [Theory]
    [InlineData("v07", "GitHub Copilot", "Command line", @"GitHubCopilotCLI\copilot.exe", @"GitHubCopilotCLI\copilot-taskbar-activator.exe")]
    [InlineData("v13", "GitHub Copilot", "Desktop app", @"Programs\GitHub Copilot\github.exe", @"Programs\GitHub Copilot\copilot.exe")]
    [InlineData("v15", "OpenClaw", "Windows Hub", @"OpenClawTray\OpenClaw.Tray.WinUI.exe", @"OpenClawTray-Dev\OpenClaw.Tray.WinUI.exe")]
    [InlineData("v18", "Hermes Agent", "Command line", @"hermes\bin\hermes.exe", @"hermes\bin\hermes.cmd")]
    [InlineData("v20", "Cursor", "IDE", @"Programs\cursor\Cursor.exe", @"Programs\cursor\cursor-agent.exe")]
    public async Task DefaultLocationRequiresTheSpecificTarget(string variant, string product, string label,
        string target, string distractor)
    {
        const string local = @"F:\ExampleLocal";
        var reads = new Reads { LocalAppData = local };
        reads.AddFile(local + "\\" + distractor);
        reads.AddFile(@"E:\ExampleOtherAccount\" + target);
        Assert.Empty((await Discover(reads)).Rows);

        reads.AddFile(local + "\\" + target);
        var row = Assert.Single((await Discover(reads)).Rows);
        Assert.Equal((variant, product, label, "F:", "Unknown", MethodEvidence.Unknown),
            (row.VariantId, row.Product, row.Variant, row.Drive, row.Method, row.Confidence));
        Assert.Equal(new TimelineFact("TargetCreated", Clue), Assert.Single(row.Evidence));
    }

    [Theory]
    [InlineData("v15", "OpenClaw", "Windows Hub", "OpenClawFoundation.OpenClaw", "rfcbke2p71se2", @"OpenClaw.Tray.WinUI.exe")]
    [InlineData("v17", "Hermes Agent", "Desktop app", "NousResearchInc.HermesAgent", "sznbd6dv1j3v4", @"app\Hermes Agent.exe")]
    public async Task PackagedAppsRequireTheExpectedFamilyAndTarget(string variant, string product,
        string label, string package, string publisherId, string target)
    {
        var reads = new Reads
        {
            Packages =
            [
                new($"{package}_1.0.0.0_arm64__{publisherId}", @"F:\ExamplePackage", Clue),
                new($"{package}_1.0.0.0_x64__example000000", @"E:\ExampleOtherPublisher"),
                new($"{package}_1.0.0.0_x64__{publisherId}", @"G:\ExampleMissingTarget"),
                new($"{package}_1.0.0.0_x64_resources_{publisherId}", @"H:\ExampleResources")
            ]
        };
        reads.AddFile(@"F:\ExamplePackage\" + target);
        reads.AddFile(@"E:\ExampleOtherPublisher\" + target);
        reads.AddFile(@"G:\ExampleMissingTarget\example.exe");
        reads.AddFile(@"H:\ExampleResources\" + target);

        var inventory = await Discover(reads);
        Assert.False(inventory.Partial);
        var row = Assert.Single(inventory.Rows);
        Assert.Equal((variant, product, label, "F:", "Unknown", MethodEvidence.Unknown),
            (row.VariantId, row.Product, row.Variant, row.Drive, row.Method, row.Confidence));
        Assert.Contains(new TimelineFact("WindowsPackage", null), row.Evidence);
        Assert.Contains(new TimelineFact("PackageDate", Clue), row.Evidence);
    }

    [Theory]
    [InlineData("Copilot CLI")]
    [InlineData("GitHub Copilot CLI")]
    public async Task CopilotWinGetRegistrationRequiresThePublishedNamePublisherAndTarget(string name)
    {
        const string publisher = "GitHub, Inc.";
        const string target = "copilot.exe";
        var reads = new Reads
        {
            Uninstall =
            [
                new(name, publisher, @"F:\ExampleInstall", "20251003"),
                new(name, "Example publisher", @"E:\ExampleOtherPublisher", null),
                new(name + " (Dev)", publisher, @"G:\ExampleOtherProduct", null),
                new(name, publisher, @"H:\ExampleMissingTarget", null)
            ]
        };
        reads.AddFile(@"F:\ExampleInstall\" + target);
        reads.AddFile(@"E:\ExampleOtherPublisher\" + target);
        reads.AddFile(@"G:\ExampleOtherProduct\" + target);
        reads.AddFile(@"H:\ExampleMissingTarget\example.exe");

        var inventory = await Discover(reads);
        Assert.False(inventory.Partial);
        var row = Assert.Single(inventory.Rows);
        Assert.Equal(("v07", "GitHub Copilot", "Command line", "F:", "Unknown", MethodEvidence.Unknown),
            (row.VariantId, row.Product, row.Variant, row.Drive, row.Method, row.Confidence));
        Assert.Contains(new TimelineFact("WindowsEntry", null), row.Evidence);
        Assert.Contains(new TimelineFact("RegistrationDate", Clue), row.Evidence);
    }

    [Theory]
    [InlineData("v14", "Qwen Code", "@qwen-code/qwen-code", "qwen", "cli-entry.js")]
    [InlineData("v16", "OpenClaw", "openclaw", "openclaw", "openclaw.mjs")]
    [InlineData("v19", "Gemini CLI", "@google/gemini-cli", "gemini", "bundle/gemini.js")]
    [InlineData("v21", "Cline", "cline", "cline", "./bin/cline")]
    public async Task GlobalPackageRequiresTheDeclaredCommandTarget(string variant, string product, string identity,
        string command, string target)
    {
        var reads = new Reads { Prefixes = [@"E:\ExampleOther", @"F:\ExampleGlobal", @"G:\ExampleIncomplete"] };
        string package = @"\node_modules\" + identity.Replace('/', '\\');
        string targetPath = "\\" + (target.StartsWith("./", StringComparison.Ordinal) ? target[2..] : target).Replace('/', '\\');
        reads.AddManifest(@"F:\ExampleGlobal" + package, identity, command, target);
        reads.AddFile(@"F:\ExampleGlobal" + package + targetPath);
        reads.AddManifest(@"E:\ExampleOther" + package, identity + "-helper", command, target);
        reads.AddFile(@"E:\ExampleOther" + package + targetPath);
        reads.AddManifest(@"G:\ExampleIncomplete" + package, identity, command, target);
        reads.AddFile(@"G:\ExampleIncomplete\" + command + ".cmd");

        var inventory = await Discover(reads);
        Assert.False(inventory.Partial);
        var row = Assert.Single(inventory.Rows);
        Assert.Equal((variant, product, "Command line", "F:", "npm", MethodEvidence.Likely),
            (row.VariantId, row.Product, row.Variant, row.Drive, row.Method, row.Confidence));
        Assert.Contains(new TimelineFact("GlobalPackage", null), row.Evidence);
        Assert.Contains(new TimelineFact("TargetCreated", Clue), row.Evidence);
    }

    [Fact]
    public async Task OpenClawCanUseItsLargerPublishedManifestShape()
    {
        const string prefix = @"F:\ExampleGlobal";
        const string package = prefix + @"\node_modules\openclaw";
        var reads = new Reads { Prefixes = [prefix] };
        reads.AddManifest(package, "openclaw", "openclaw", "openclaw.mjs", 155 * 1024);
        reads.AddFile(package + @"\openclaw.mjs");

        var inventory = await Discover(reads);
        Assert.False(inventory.Partial);
        var row = Assert.Single(inventory.Rows);
        Assert.Equal(("v16", "npm", MethodEvidence.Likely), (row.VariantId, row.Method, row.Confidence));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QwenStandaloneRequiresBothDefaultTargets(bool launcherPresent)
    {
        const string local = @"F:\ExampleLocal";
        const string launcher = @"\qwen-code\bin\qwen.cmd";
        const string runtime = @"\qwen-code\qwen-code\lib\cli-entry.js";
        var reads = new Reads { LocalAppData = local };
        reads.AddFile(local + (launcherPresent ? launcher : runtime));
        reads.AddFile(@"E:\ExampleOtherAccount" + (launcherPresent ? runtime : launcher));

        var incomplete = await Discover(reads);
        Assert.False(incomplete.Partial);
        Assert.Empty(incomplete.Rows);

        reads.AddFile(local + (launcherPresent ? runtime : launcher));
        var inventory = await Discover(reads);
        Assert.False(inventory.Partial);
        var row = Assert.Single(inventory.Rows);
        Assert.Equal(("v14", "Qwen Code", "Command line", "F:", "Unknown", MethodEvidence.Unknown),
            (row.VariantId, row.Product, row.Variant, row.Drive, row.Method, row.Confidence));
        Assert.Equal(new TimelineFact("TargetCreated", Clue), Assert.Single(row.Evidence));
    }

    private static Task<InstallationInventory> Discover(Reads reads) =>
        new WindowsStorageDiscovery(reads, _ => StorageInstallationCatalogue.Parse(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath))),
            new StorageDiscoveryGate(), TimeSpan.FromSeconds(5)).ReadInstallationsAsync(default);

    private sealed class Reads : IStorageDiscoveryReads
    {
        private readonly Dictionary<string, StorageDiscoveryFile> _files = new(StringComparer.OrdinalIgnoreCase);
        public UninstallRegistration[] Uninstall { get; init; } = [];
        public PackagedRegistration[] Packages { get; init; } = [];
        public string[] Prefixes { get; init; } = [];
        public string? LocalAppData { get; init; }

        public IEnumerable<DriveFact> FixedDrives(StorageDiscoveryBudget budget) => [];
        public IEnumerable<LinuxRegistration> WslRegistrations(StorageDiscoveryBudget budget) => [];
        public IEnumerable<UninstallRegistration> UninstallEntries(IReadOnlySet<string> selectedNames, StorageDiscoveryBudget budget) =>
            Uninstall.Where(entry => selectedNames.Contains(entry.Name));
        public IEnumerable<PackagedRegistration> RegisteredPackages(string family, StorageDiscoveryBudget budget) =>
            Packages.Where(package => package.FullName.StartsWith(family.Split('_')[0] + "_", StringComparison.OrdinalIgnoreCase));
        public IEnumerable<string> NpmPrefixes(StorageDiscoveryBudget budget) => Prefixes;
        public string? KnownFolder(string key) => key == "localAppData" ? LocalAppData : null;
        public StorageDiscoveryFile? FileAt(string path, StorageDiscoveryBudget budget, int maxBytes = 0)
        {
            var file = _files.GetValueOrDefault(path);
            if (maxBytes > 0 && file?.Content is { } content && content.Length > maxBytes)
            {
                budget.Incomplete();
                return null;
            }
            return file;
        }

        public void AddFile(string path) => _files[path] = new(Clue);

        public void AddManifest(string package, string identity, string command, string target, int padding = 0) =>
            _files[package + @"\package.json"] =
                new(Clue, Encoding.UTF8.GetBytes(
                    $$$"""{"name":"{{{identity}}}","bin":{"{{{command}}}":"{{{target}}}"},"description":"{{{new string('x', padding)}}}"}"""));
    }
}
