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
        var source = new InvalidImage();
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
        public string Mapping { get; set; } = @"\Device\HarddiskVolume91";
        public int MachineCalls { get; private set; }
        public uint? LogicalDriveMask() { MachineCalls++; return 1u << (drive - 'A'); }
        public string? DriveMapping(char letter) => letter == drive ? Mapping : null;
        public PreparationDriveKind GetDriveType(string root) => PreparationDriveKind.Fixed;
        public PreparationVolumeCapacity? ReadCapacity(string root) => new(100_000, 50_000, 50_000);
        public (string Name, uint Flags)? ReadFileSystem(string root) => ("NTFS", 0);
        public (uint Sectors, uint Bytes)? ReadClusterGeometry(string root) => null;
    }

    private sealed class InvalidImage : IPreparationMetadataSource, IDirectorySource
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
            return new(new(DirectoryReadState.Complete), new(FileAttributes.Normal, 0, 0, 0, 0, HasInvalidSize: true));
        }
    }

    public void Dispose() => Directory.Delete(scratch, recursive: true);
}
