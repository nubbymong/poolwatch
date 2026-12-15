using System.Reflection;
using PoolWatch.Core.Storage;
using PoolWatch.Ui;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public class StorageWatchNavigationTests
{
    [Fact]
    public void BothWatchesHaveIndependentlyAccessibleEntriesAndRoutes()
    {
        int memory = 0, storage = 0;
        using var tips = new ToolTip();
        using var navigation = new SuiteSidebar(area =>
        {
            if (area == SuiteArea.Memory) memory++;
            if (area == SuiteArea.Storage) storage++;
        }, value => value, tips);

        var memoryButton = Assert.Single(navigation.Controls.Cast<Control>(), c => c.AccessibleName == "Memory Watch");
        var storageButton = Assert.Single(navigation.Controls.Cast<Control>(), c => c.AccessibleName == "Storage Watch");
        Assert.True(memoryButton.TabStop);
        Assert.True(storageButton.TabStop);

        // WinForms sends OnClick for both the keyboard and mouse. No window is shown.
        Click(storageButton);
        Assert.Equal((0, 1), (memory, storage));
        Click(memoryButton);
        Assert.Equal((1, 1), (memory, storage));
    }

    [Fact]
    public void TheUiJobChecksEveryStorageStepAndBothViews()
    {
        var script = File.ReadAllText(Path.Combine(TrayIconsTests.RepoRoot(), "ci", "m4-ui.ps1"));
        const string smoke = "if (Test-Path $smokeFile) {", prefix = "$names = ";
        var list = Assert.Single(ScriptCode.StatementsIn(script, prefix, smoke));
        var files = ScriptCode.StringList(list[prefix.Length..]);
        Assert.NotNull(files);
        Assert.Contains("11-storage-00-clean-welcome.png", files);
        Assert.Contains("11-storage-13-request-preview.png", files);
        Assert.Contains("11-storage-local-review.png", files);
        Assert.Contains("11-storage-local-confirmed.png", files);
        foreach (var step in Enum.GetValues<StorageStep>())
            Assert.Contains(StorageWatchSmoke.ScreenshotName(step), files);
        foreach (string view in new[] { "$simple", "$f" })
        {
            string start = "Assert-True ((@(" + view + ".watches) -join '|') -eq 'Memory Watch|Process Watch|Service Watch|Storage Watch')";
            Assert.Single(ScriptCode.StatementsIn(script, start, smoke));
        }
    }

    private static void Click(Control control) => typeof(Control)
        .GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(control, [EventArgs.Empty]);
}
