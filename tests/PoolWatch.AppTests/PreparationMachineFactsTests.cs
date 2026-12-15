using PoolWatch.Core.Setup;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.AppTests;

public sealed class PreparationMachineFactsTests
{
    private const string FixedRoot = @"\\?\GLOBALROOT\Device\HarddiskVolume7\";

    [Theory]
    [InlineData("NTFS", PreparationFileSystem.Ntfs, PreparationVolumeSizing.LogicalLength, null)]
    [InlineData("refs", PreparationFileSystem.ReFs, PreparationVolumeSizing.LogicalLength, null)]
    [InlineData("exFAT", PreparationFileSystem.ExFat, PreparationVolumeSizing.AllocationEstimate, 32768L)]
    [InlineData("FAT32", PreparationFileSystem.Fat32, PreparationVolumeSizing.AllocationEstimate, 32768L)]
    [InlineData("unexpected", PreparationFileSystem.Unknown, PreparationVolumeSizing.NotMeasured, null)]
    public void Classifies_file_system_without_retaining_the_native_name(string fs, PreparationFileSystem expected,
        PreparationVolumeSizing sizing, long? clusterBytes)
    {
        var source = new VolumeSource { FileSystem = (fs, 17u) };
        var volume = Assert.Single(new MachineFacts(source).Read().Volumes);

        Assert.Equal('D', volume.DriveLetter);
        Assert.Equal(PreparationDriveKind.Fixed, volume.DriveKind);
        Assert.Equal(expected, volume.FileSystem);
        Assert.Equal(sizing, volume.Sizing);
        Assert.Equal(expected == PreparationFileSystem.Unknown ? PreparationVolumeReason.UnsupportedFileSystem : PreparationVolumeReason.None,
            volume.Reason);
        Assert.Equal(clusterBytes, volume.ClusterBytes);
        Assert.Equal(17u, volume.FileSystemFlags);
        Assert.Equal(new PreparationVolumeCapacity(30, 40, 10), volume.Capacity);
        Assert.Equal([FixedRoot], source.TypeCalls);
        Assert.Equal([FixedRoot], source.CapacityCalls);
        Assert.Equal([FixedRoot], source.FileSystemCalls);
        if (clusterBytes.HasValue) Assert.Equal([FixedRoot], source.GeometryCalls);
        else Assert.Empty(source.GeometryCalls);
    }

    [Fact]
    public void Unreadable_file_system_is_not_measured_even_with_capacity()
    {
        var source = new VolumeSource { FileSystem = null };
        var volume = Assert.Single(new MachineFacts(source).Read().Volumes);

        Assert.Equal(PreparationFileSystem.Unknown, volume.FileSystem);
        Assert.Equal(PreparationVolumeSizing.NotMeasured, volume.Sizing);
        Assert.Equal(PreparationVolumeReason.FileSystemUnavailable, volume.Reason);
        Assert.Null(volume.FileSystemFlags);
        Assert.NotNull(volume.Capacity);
    }

    [Theory]
    [InlineData(0u, 512u)]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    public void Fat_with_impossible_geometry_cannot_be_sized(uint sectors, uint bytes)
    {
        var source = new VolumeSource { FileSystem = ("FAT32", 0u), Geometry = (sectors, bytes) };
        var volume = Assert.Single(new MachineFacts(source).Read().Volumes);

        Assert.Equal(PreparationVolumeSizing.NotMeasured, volume.Sizing);
        Assert.Equal(PreparationVolumeReason.ClusterGeometryUnavailable, volume.Reason);
        Assert.Null(volume.ClusterBytes);
    }

    [Theory]
    [InlineData(@"\Device\LanmanRedirector\;X:fixture", PreparationDriveKind.Network)]
    [InlineData(@"\Device\Mup\fixture", PreparationDriveKind.Network)]
    [InlineData(@"\??\D:\fixture", PreparationDriveKind.Unknown)]
    [InlineData(@"\Device\HarddiskVolume7\fixture", PreparationDriveKind.Unknown)]
    [InlineData(@"\Device\HarddiskVolume7/", PreparationDriveKind.Unknown)]
    [InlineData(@"\Device\HarddiskVolume７", PreparationDriveKind.Unknown)]
    [InlineData(@"\Device\CdRom0", PreparationDriveKind.Optical)]
    [InlineData(@"\Device\Floppy0", PreparationDriveKind.Removable)]
    [InlineData(null, PreparationDriveKind.Unknown)]
    public void Unsafe_or_unsupported_mapping_gets_no_drive_probe(string? mapping, PreparationDriveKind kind)
    {
        var source = new VolumeSource { Mapping = mapping };
        var volume = Assert.Single(new MachineFacts(source).Read().Volumes);

        Assert.Equal(kind, volume.DriveKind);
        Assert.Equal(PreparationVolumeSizing.NotMeasured, volume.Sizing);
        Assert.NotEqual(PreparationVolumeReason.None, volume.Reason);
        Assert.Null(volume.Capacity);
        Assert.Empty(source.TypeCalls);
        Assert.Empty(source.CapacityCalls);
        Assert.Empty(source.FileSystemCalls);
        Assert.Empty(source.GeometryCalls);
    }

    [Theory]
    [InlineData(PreparationDriveKind.Removable)]
    [InlineData(PreparationDriveKind.Network)]
    [InlineData(PreparationDriveKind.Offline)]
    [InlineData(PreparationDriveKind.Unknown)]
    public void Only_a_fixed_drive_gets_file_system_or_capacity_calls(PreparationDriveKind kind)
    {
        var source = new VolumeSource { DriveKind = kind };
        var volume = Assert.Single(new MachineFacts(source).Read().Volumes);

        Assert.Equal(kind, volume.DriveKind);
        Assert.Equal(PreparationVolumeSizing.NotMeasured, volume.Sizing);
        Assert.Null(volume.Capacity);
        Assert.Equal([FixedRoot], source.TypeCalls);
        Assert.Empty(source.CapacityCalls);
        Assert.Empty(source.FileSystemCalls);
        Assert.Empty(source.GeometryCalls);
    }

    [Fact]
    public void Capacity_failure_and_sizing_eligibility_are_independent()
    {
        var source = new VolumeSource { Capacity = null };
        var volume = Assert.Single(new MachineFacts(source).Read().Volumes);

        Assert.Null(volume.Capacity);
        Assert.Equal(PreparationVolumeSizing.LogicalLength, volume.Sizing);
    }

    [Fact]
    public void Drive_list_is_bounded_and_does_not_infer_disk_groups_from_a_mapping()
    {
        var source = new VolumeSource { DriveMask = uint.MaxValue };
        var facts = new MachineFacts(source).Read();

        Assert.False(facts.VolumeListUnavailable);
        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ", new string(facts.Volumes.Select(v => v.DriveLetter).ToArray()));
        Assert.All(facts.Volumes, volume => Assert.Null(volume.DiskGroup));
        Assert.Equal(26, source.MappingCalls.Count);
        Assert.Equal([FixedRoot], source.TypeCalls);
        Assert.Equal([FixedRoot], source.CapacityCalls);
        Assert.Equal([FixedRoot], source.FileSystemCalls);
    }

    [Fact]
    public void Failed_listing_is_distinct_from_no_drives()
    {
        var source = new VolumeSource { DriveMask = null };
        var facts = new MachineFacts(source).Read();
        Assert.True(facts.VolumeListUnavailable);
        Assert.Empty(facts.Volumes);
        Assert.Empty(source.MappingCalls);
    }

    [Theory]
    [InlineData("ReFS", true)]
    [InlineData("NTFS", null)]
    public void Reuses_dev_drive_facts_only_when_the_live_letter_and_file_system_match(string cachedName, bool? expected)
    {
        var source = new VolumeSource { FileSystem = ("ReFS", 2u) };
        var cache = new EnvironmentFacts
        {
            ScannedUtc = DateTime.UnixEpoch,
            WindowsName = "Windows fixture",
            Build = "1",
            Architecture = "x64",
            Volumes = [new(@"D:\", cachedName, true, true)],
        };

        var volume = Assert.Single(new MachineFacts(source).Read(cache).Volumes);
        Assert.Equal(expected, volume.IsDevDrive);
        Assert.Equal(expected, volume.DevDriveTrusted);
        Assert.Equal([FixedRoot], source.FileSystemCalls);
    }

    [Fact]
    public void Stops_after_cancellation_inside_a_source_call()
    {
        using var cancellation = new CancellationTokenSource();
        var source = new VolumeSource { AfterCapacity = cancellation.Cancel };
        Assert.Throws<OperationCanceledException>(() => new MachineFacts(source).Read(cancellationToken: cancellation.Token));
        Assert.Empty(source.FileSystemCalls);
        Assert.Empty(source.GeometryCalls);
    }

    private sealed class VolumeSource : IPreparationVolumeSource
    {
        public uint? DriveMask { get; init; } = 1u << 3;
        public string? Mapping { get; init; } = @"\Device\HarddiskVolume7";
        public PreparationDriveKind DriveKind { get; init; } = PreparationDriveKind.Fixed;
        public (string Name, uint Flags)? FileSystem { get; init; } = ("NTFS", 17u);
        public PreparationVolumeCapacity? Capacity { get; init; } = new(30, 40, 10);
        public (uint Sectors, uint Bytes)? Geometry { get; init; } = (64, 512);
        public Action? AfterCapacity { get; init; }
        public List<char> MappingCalls { get; } = [];
        public List<string> TypeCalls { get; } = [];
        public List<string> CapacityCalls { get; } = [];
        public List<string> FileSystemCalls { get; } = [];
        public List<string> GeometryCalls { get; } = [];

        public uint? LogicalDriveMask() => DriveMask;

        public string? DriveMapping(char letter)
        {
            MappingCalls.Add(letter);
            return Mapping;
        }

        public PreparationDriveKind GetDriveType(string root)
        {
            TypeCalls.Add(root);
            return DriveKind;
        }

        public PreparationVolumeCapacity? ReadCapacity(string root)
        {
            CapacityCalls.Add(root);
            AfterCapacity?.Invoke();
            return Capacity;
        }

        public (string Name, uint Flags)? ReadFileSystem(string root)
        {
            FileSystemCalls.Add(root);
            return FileSystem;
        }

        public (uint Sectors, uint Bytes)? ReadClusterGeometry(string root)
        {
            GeometryCalls.Add(root);
            return Geometry;
        }
    }
}
