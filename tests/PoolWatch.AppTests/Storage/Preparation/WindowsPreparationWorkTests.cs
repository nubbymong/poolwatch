using System.Text.Json;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.AppTests;

public sealed class WindowsPreparationWorkTests : IDisposable
{
    private readonly string scratch = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, "preparation-work-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public async Task Approved_runner_reads_real_catalogue_and_only_named_scratch_images()
    {
        string profile = Path.Combine(scratch, "profile");
        string local = Path.Combine(profile, "AppData", "Local");
        Put(Path.Combine(local, "Temp", "one.bin"), 7);
        Put(Path.Combine(local, "Temp", "one", "two", "deeper.bin"), 113);
        Put(Path.Combine(local, "Docker", "wsl", "disk", "docker_data.vhdx"), 11);
        Put(Path.Combine(local, "Docker", "wsl", "disk", "not-selected.vhdx"), 101);
        Put(Path.Combine(local, "Packages", "distribution", "LocalState", "ext4.vhdx"), 13);
        Put(Path.Combine(local, "Packages", "another", "LocalState", "unspecified.vhdx"), 103);
        Put(Path.Combine(local, "JetBrains", "one", "caches", "cache.bin"), 17);
        Put(Path.Combine(profile, ".codex", "worktrees", "repo", ".git"), 1);
        Put(Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe"), 1);
        var catalogue = Catalogue();
        var volumes = new VolumeFixture(char.ToUpperInvariant(scratch[0]));
        var source = new Enumerator();
        int loads = 0;
        var work = new WindowsPreparationWork(_ => { loads++; return catalogue; },
            () => new PreparationLocations(profile, Path.Combine(scratch, "windows"), _ => null),
            () => null, volumes, _ => (source, source));
        var store = new MemoryStore();
        using var runner = new PreparationRunner(store, work, () => LivePicture.Conservative, headroom: () => true);
        await runner.Initialise();
        Assert.Equal(0, loads);
        Assert.Equal(0, volumes.MachineCalls);

        await runner.Start();
        var run = Assert.IsType<PreparationRun>(runner.Snapshot.Run);
        Assert.Equal(PreparationStatus.Measured, run.Status);
        Assert.True(run.Valid());
        Assert.Equal(1, loads);
        Assert.Equal(24, run.Results.Where(result => run.Plan.Single(p => p.Id == result.Id).Purpose == "DiskImage")
            .Sum(result => result.Bytes.GetValueOrDefault()));
        Assert.Equal(7, Assert.Single(run.Results, result => result.Id == "user-temp").Bytes);
        Assert.All(run.Plan, root => Assert.InRange(root.Depth, 0, 1));
        Assert.True(Assert.Single(run.Machine!.Volumes).WindowsSystem);
        Assert.Contains("Windows system", Assert.Single(PreparationModel.Build(run).Drives.Rows).Label);
        Assert.Contains(run.Results, result => result.Bytes == 17);
        Assert.Contains(run.Results, result => result.Markers == 1);
        Assert.Contains(work.HarnessDisplay(run), tool => tool.Id == "codex" && tool.DisplayName == "Codex" &&
            tool.Evidence == HarnessEvidence.Verified && tool.TemporaryBehaviour is not null);
        Assert.DoesNotContain(scratch, JsonSerializer.Serialize(run), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Moving_a_binding_changes_scope_and_an_old_plan_cannot_measure_on_a_repointed_drive()
    {
        string profile = Path.Combine(scratch, "profile");
        var catalogue = Catalogue();
        var volumes = new VolumeFixture(char.ToUpperInvariant(scratch[0]));
        var source = new Enumerator();
        var work = new WindowsPreparationWork(_ => catalogue,
            () => new PreparationLocations(profile, Path.Combine(scratch, "windows"), _ => null),
            () => null, volumes, _ => (source, source));
        var scope = Assert.IsType<PreparationScope>(work.Pin(default));
        var facts = work.Drives(default);
        var old = Assert.Single(scope.Plan, p => p.Id == "user-temp");
        volumes.Mapping = @"\Device\HarddiskVolume97";
        Assert.Equal(RootReason.Changed, work.Measure(old, facts, new Budget(), default).Reason);
        Assert.NotEqual(scope.ScopeDigest, work.Pin(default)?.ScopeDigest);
    }

    [Fact]
    public async Task Runner_requires_a_new_start_if_a_drive_mapping_changed_while_paused()
    {
        var catalogue = Catalogue();
        var volumes = new VolumeFixture(char.ToUpperInvariant(scratch[0]));
        var source = new Enumerator();
        var work = new WindowsPreparationWork(_ => catalogue,
            () => new PreparationLocations(Path.Combine(scratch, "profile"), Path.Combine(scratch, "windows"), _ => null),
            () => null, volumes, _ => (source, source));
        var store = new MemoryStore();
        using var runner = new PreparationRunner(store, work, () => LivePicture.Busy);
        await runner.Initialise();
        await runner.Start();
        Assert.Equal(PreparationStatus.Paused, runner.Snapshot.Run?.Status);
        Assert.Equal(0, volumes.MachineCalls);

        volumes.Mapping = @"\Device\HarddiskVolume98";
        await runner.Resume();
        Assert.Equal(PreparationProblem.Changed, runner.Snapshot.Problem);
        Assert.Equal(0, volumes.MachineCalls);
    }
    [Fact]
    public void Exact_image_cannot_turn_an_invalid_length_into_a_zero_observation()
    {
        string profile = Path.Combine(scratch, "profile");
        var catalogue = Catalogue();
        var volumes = new VolumeFixture(char.ToUpperInvariant(scratch[0]));
        var source = new ImageFixture(0, 0, invalid: true);
        var work = new WindowsPreparationWork(_ => catalogue,
            () => new PreparationLocations(profile, Path.Combine(scratch, "windows"), _ => null),
            () => null, volumes, _ => (source, source));
        var scope = Assert.IsType<PreparationScope>(work.Pin(default));
        var disk = catalogue.Preparation!.Roots.Single(root => root.Purpose == PreparationPurpose.DiskImage &&
            root.Suffix.EndsWith("docker_data.vhdx", StringComparison.Ordinal));
        var root = Assert.Single(scope.Plan, p => p.Id == disk.Id);
        var result = work.Measure(root, work.Drives(default), new Budget(), default);
        Assert.Null(result.Bytes);
        Assert.Equal(RootReason.InvalidLength, result.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fat_disk_image_uses_logical_length_without_a_cluster_estimate(bool geometryAvailable)
    {
        var catalogue = Catalogue();
        var volumes = new VolumeFixture(char.ToUpperInvariant(scratch[0]))
        {
            FileSystem = "FAT32", Geometry = geometryAvailable ? (8u, 512u) : null
        };
        var source = new ImageFixture(11, 4096);
        var work = new WindowsPreparationWork(_ => catalogue,
            () => new PreparationLocations(Path.Combine(scratch, "profile"), Path.Combine(scratch, "windows"), _ => null),
            () => null, volumes, _ => (source, source));
        var scope = Assert.IsType<PreparationScope>(work.Pin(default));
        var disk = catalogue.Preparation!.Roots.Single(root => root.Purpose == PreparationPurpose.DiskImage &&
            root.Suffix.EndsWith("docker_data.vhdx", StringComparison.Ordinal));
        var root = Assert.Single(scope.Plan, p => p.Id == disk.Id);
        var result = work.Measure(root, work.Drives(default), new Budget(), default);
        Assert.Equal(RootStatus.Complete, result.Status);
        Assert.Equal(11, result.Bytes);
    }

    [Fact]
    public void Unsupported_configured_override_remains_a_gap_while_unset_override_is_omitted()
    {
        var catalogue = Catalogue();
        var volumes = new VolumeFixture(char.ToUpperInvariant(scratch[0]));
        var source = new ImageFixture(0, 0);
        const string rejected = @"\\example\share\pip";
        string? configured = null;
        var work = new WindowsPreparationWork(_ => catalogue,
            () => new PreparationLocations(Path.Combine(scratch, "profile"), Path.Combine(scratch, "windows"),
                name => name == "PIP_CACHE_DIR" ? configured : null), () => null, volumes, _ => (source, source));
        var unset = Assert.IsType<PreparationScope>(work.Pin(default));
        Assert.DoesNotContain(unset.Plan, root => root.Id == "pip:override");
        Assert.Contains(unset.Plan, root => root.Id == "pip");

        configured = rejected;
        var unsupported = Assert.IsType<PreparationScope>(work.Pin(default));
        Assert.NotEqual(unset.ScopeDigest, unsupported.ScopeDigest);
        var plan = Assert.Single(unsupported.Plan, root => root.Id == "pip:override");
        var gap = work.Measure(plan, work.Drives(default), new Budget(), default);
        Assert.Equal(RootStatus.Skipped, gap.Status);
        Assert.Equal(RootReason.NotApproved, gap.Reason);
        Assert.Null(gap.Drive);
        Assert.Null(gap.Bytes);
        Assert.DoesNotContain("example", JsonSerializer.Serialize(unsupported) + JsonSerializer.Serialize(gap));
        Assert.Contains(unsupported.Plan, root => root.Id == "pip");
    }
    private static StorageInstallationCatalogue Catalogue() =>
        StorageInstallationCatalogue.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            StorageInstallationCatalogue.RelativePath)))!;

    private static void Put(string path, int length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[length]);
    }

    private sealed class MemoryStore : IPreparationStore
    {
        private PreparationRun? run;
        public SavedPreparation Load() => run is null ? new(PreparationLoad.Pending) : new(PreparationLoad.Saved, run);
        public bool Save(PreparationRun next, bool replaceCorrupt = false)
        {
            Assert.True(next.Valid());
            run = next;
            return true;
        }
    }

    private sealed class VolumeFixture(char drive) : IPreparationVolumeSource
    {
        public string FileSystem { get; init; } = "NTFS";
        public (uint Sectors, uint Bytes)? Geometry { get; init; }
        public string Mapping { get; set; } = @"\Device\HarddiskVolume91";
        public int MachineCalls { get; private set; }
        public uint? LogicalDriveMask() { MachineCalls++; return 1u << (drive - 'A'); }
        public string? DriveMapping(char letter) => letter == drive ? Mapping : null;
        public PreparationDriveKind GetDriveType(string root) => PreparationDriveKind.Fixed;
        public PreparationVolumeCapacity? ReadCapacity(string root) => new(100_000, 50_000, 50_000);
        public (string Name, uint Flags)? ReadFileSystem(string root) => (FileSystem, 0);
        public (uint Sectors, uint Bytes)? ReadClusterGeometry(string root) => Geometry;
    }

    private sealed class ImageFixture(long length, long allocation, bool invalid = false) : IPreparationMetadataSource, IDirectorySource
    {
        public IDirectoryRoot OpenRoot(string approvedRoot) => throw new InvalidOperationException("A disk image must not walk a directory");
        public DirectoryReadResult ReadPattern(string approvedRoot, string path, PreparationEntryKind kind,
            PreparationMatchVisitor visit, BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This disk image has a literal name");

        public PreparationMetadataResult ReadExact(string approvedRoot, string absolutePath, PreparationEntryKind kind,
            BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default)
        {
            Assert.Equal(PreparationEntryKind.File, kind);
            Assert.EndsWith("docker_data.vhdx", absolutePath, StringComparison.Ordinal);
            Assert.True(checkpoint?.Invoke(1));
            return new(new(DirectoryReadState.Complete), new(FileAttributes.Normal, length, allocation, 0, 0, HasInvalidSize: invalid));
        }
    }

    public void Dispose() => Directory.Delete(scratch, recursive: true);
}
