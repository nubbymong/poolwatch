using System.Reflection;
using PoolWatch.Ui;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public class StorageWatchNavigationTests
{
    [Fact]
    public void BothWatchesHaveIndependentlyAccessibleEntriesAndRoutes()
    {
        // A late-bound fixture keeps the test runnable before the application has a watch bar.
        var type = typeof(MainForm).Assembly.GetType("PoolWatch.Ui.StorageWatch.WatchNavigation");
        Assert.NotNull(type);
        int memory = 0, storage = 0;
        using var navigation = (Control)Activator.CreateInstance(type,
            (Action)(() => memory++), (Action)(() => storage++), (Func<int, int>)(value => value))!;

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

    private static void Click(Control control) => typeof(Control)
        .GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(control, [EventArgs.Empty]);
}
