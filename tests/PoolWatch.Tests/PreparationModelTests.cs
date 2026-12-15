using System.Text.Json;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Tests;

public sealed class PreparationModelTests
{
    [Fact]
    public void Ntfs_overview_has_four_blocks_with_observed_values_and_no_remainder()
    {
        var model = PreparationModel.Build(Fixture());
        Assert.Equal(["Drives", "Coding tools", "Observed space", "Repositories and worktrees"],
            new[] { model.Drives.Title, model.Harnesses.Title, model.Space.Title, model.Repositories.Title });
        var drive = Assert.Single(model.Drives.Rows);
        Assert.Equal("D:", drive.Label);
        Assert.Contains("100,000 bytes total", drive.Value);
        Assert.Equal("Capacity recorded for 1 drive.", model.Drives.Summary);
        Assert.Equal("1 verified, 1 possible trace.", PreparationModel.Build(Fixture() with
            { Harnesses = [new("cli", HarnessEvidence.Verified, false, false), new("app", HarnessEvidence.Trace, false, true)] }).Harnesses.Summary);
        Assert.Contains("30,000 bytes used", drive.Value);
        Assert.Equal("Not measured", PreparationModel.Build(Fixture() with { Harnesses = [] }).Harnesses.Summary);
        Assert.Contains("counted at each name", drive.Caveat);
        var bar = Assert.IsType<PreparationBar>(drive.Bar);
        Assert.Equal(100_000UL, bar.TotalBytes);
        Assert.Equal(70_000UL, bar.FreeBytes);
        Assert.Equal(["WindowsTemporary", "ToolTemporary", "Cache"], bar.Segments.Select(segment => segment.Purpose));
        Assert.Equal([10UL, 20, 40], bar.Segments.Select(segment => segment.Bytes));
        Assert.Equal(["10 bytes", "20 bytes", "40 bytes"], model.Space.Rows.Select(row => row.Value));
        Assert.Equal("2 markers", Assert.Single(model.Repositories.Rows).Value);
        Assert.DoesNotContain("remainder", JsonSerializer.Serialize(model), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(PreparationFileSystem.ReFs, PreparationVolumeSizing.LogicalLength, "share storage")]
    [InlineData(PreparationFileSystem.ExFat, PreparationVolumeSizing.AllocationEstimate, "rounding to the cluster size")]
    [InlineData(PreparationFileSystem.Fat32, PreparationVolumeSizing.AllocationEstimate, "rounding to the cluster size")]
    public void File_system_caveats_are_specific(PreparationFileSystem fs, PreparationVolumeSizing sizing, string caveat)
    {
        var run = Fixture(fs, sizing);
        var model = PreparationModel.Build(run);
        Assert.Contains(caveat, Assert.Single(model.Drives.Rows).Caveat);
        Assert.All(model.SpaceDetails.Where(row => row.Label != "WSL virtual disk"), row => Assert.Contains(caveat, row.Caveat));
    }

    [Fact]
    public void Wsl_details_show_virtual_disk_bytes_without_adding_a_category_or_linux_value()
    {
        var model = PreparationModel.Build(Fixture());
        var wsl = Assert.Single(model.SpaceDetails, row => row.Label == "WSL virtual disk");
        Assert.Equal('D', wsl.DriveLetter);
        Assert.Equal("100 bytes", wsl.Value);
        Assert.Contains("inside Linux", wsl.Caveat);
        Assert.DoesNotContain(model.Space.Rows, row => row.Label == "WSL virtual disk");
    }

    [Fact]
    public void The_bar_keeps_observed_categories_when_the_separate_disk_image_is_large()
    {
        var run = Fixture();
        run.Results[3] = run.Results[3] with { Bytes = 40_000 };
        run.Results[2] = run.Results[2] with { Status = RootStatus.Partial, Reason = RootReason.Limit };

        var model = PreparationModel.Build(run);

        var drive = Assert.Single(model.Drives.Rows);
        Assert.Equal(3, drive.Bar?.Segments.Length);
        Assert.Equal("Partial coverage", Assert.Single(model.Space.Rows, row => row.Label == "Caches").Coverage);
    }

    [Fact]
    public void Missing_measurement_and_flagged_harness_stay_plain_and_private()
    {
        var run = Fixture(PreparationFileSystem.Unknown, PreparationVolumeSizing.NotMeasured) with
        {
            Harnesses = [new("tool", HarnessEvidence.Verified, false, true), new(@"fixture\secret", HarnessEvidence.Trace, false, false)],
            Results = [RootResult.Skip("nt", RootReason.Denied, 'D')],
        };
        var model = PreparationModel.Build(run);

        Assert.Equal("Not measured", Assert.Single(model.Drives.Rows).Value);
        Assert.All(model.Space.Rows, row => Assert.Equal("Not measured", row.Value));
        Assert.Equal("Not measured", Assert.Single(model.Repositories.Rows).Value);
        Assert.Equal("tool", Assert.Single(model.Harnesses.Rows).Id);
        var json = JsonSerializer.Serialize(model);
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("readable", model.Harnesses.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Harness_block_shows_five_leading_rows_and_keeps_all_evidence_in_detail()
    {
        var harnesses = Enumerable.Range(1, 7).Select(index => new HarnessFact("tool-" + index, HarnessEvidence.Verified, false, false));
        var model = PreparationModel.Build(Fixture() with { Harnesses = [.. harnesses, new("absent", HarnessEvidence.Absent, true, false)] });

        Assert.Equal(5, model.Harnesses.Leading.Length);
        Assert.Equal(2, model.Harnesses.Remaining);
        Assert.Equal(8, model.Harnesses.Rows.Length);
    }

    private static PreparationRun Fixture(PreparationFileSystem fs = PreparationFileSystem.Ntfs,
        PreparationVolumeSizing sizing = PreparationVolumeSizing.LogicalLength)
    {
        RootPlan[] plan =
        [
            new("nt", PreparationPhase.Temporary, 1, "WindowsTemporary"),
            new("tool", PreparationPhase.Temporary, 1, "ToolTemporary"),
            new("cache", PreparationPhase.Caches, 6, "Cache"),
            new("disk", PreparationPhase.Caches, 0, "DiskImage") { HarnessId = "wsl" },
            new("repo", PreparationPhase.Markers, 6, "Repository"),
        ];
        var volume = new PreparationVolumeFact('D', PreparationDriveKind.Fixed, fs, sizing, PreparationVolumeReason.None,
            new(100_000, 70_000, 70_000), null, null, null, false, null);
        return PreparationRun.Begin(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "fixture", new string('f', 64), plan) with
        {
            Machine = new([volume], false), Entries = 6, Completed = DateTimeOffset.UnixEpoch.AddHours(1),
            Status = PreparationStatus.Measured, Phase = PreparationPhase.Compose,
            Results = [Size("nt", 10), Size("tool", 20), Size("cache", 40), Size("disk", 100),
                new("repo", 'D', RootStatus.Complete, RootReason.None, PreparationLimit.None, 2, null, 2, false, 0, 0, 0, 1)],
        };
    }

    private static RootResult Size(string id, long length) =>
        new(id, 'D', RootStatus.Complete, RootReason.None, PreparationLimit.None, 1, length, null, false, 0, 0, 0, 1);
}
