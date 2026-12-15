using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;
using PoolWatch.Ui;
using PoolWatch.Ui.StorageWatch;

namespace PoolWatch.AppTests;

[Collection(nameof(WholeWindowLayout))]
public sealed class OverviewPanelTests
{
    internal static OverviewFacts Example(bool advanced) => new(
        new("41 of 64 GB in use", "Kernel pool steady over the last 10 minutes.", "Automatic clearing on. Token leak protection on.", advanced ? "1.8 GB in the kernel pool" : null),
        new("2 busy apps", "High background activity over 30 minutes.", "End a selected app after confirmation.", advanced ? "Peak average usage of 1.7 cores" : null),
        new("3 startup changes", "2 services and 1 startup app.", "Review or restore changes.", advanced ? "Profile applied at sign-in" : null),
        null, "Memory Guard cleared 420 MB at 13:24.");

    [Theory]
    [InlineData(656, 415, 100)]
    [InlineData(892, 547, 100)]
    [InlineData(880, 500, 150)]
    [InlineData(660, 444, 200)]
    public void CardsFitTheirTextHaveActionsAndExposeGuardToTheKeyboard(int width, int height, int percent)
    {
        int S(int logical) => logical * percent / 100;
        using var font = new Font("Segoe UI", 9f * percent / 100);
        var opened = new List<SuiteArea>();
        using var panel = new OverviewPanel(S, opened.Add) { Size = new Size(S(width), S(height)), Font = font, Visible = true };
        var pending = StorageOverviewText.Of(StorageStep.Welcome);
        panel.Display(Example(false), pending);
        panel.PerformLayout();
        var buttons = panel.Controls.OfType<Button>().OrderBy(b => b.TabIndex).ToArray();
        Assert.Equal(4, buttons.Length);
        foreach (bool advanced in new[] { true, false })
        {
            panel.Display(Example(advanced), pending);
            panel.PerformLayout();
            Assert.All(buttons, b =>
            {
                Assert.True(b.TabStop);
                Assert.Contains("Watch", b.AccessibleName);
                Assert.Contains("Guard", b.AccessibleDescription);
                Assert.True(b.Width > 0 && b.Height >= b.GetPreferredSize(new Size(b.Width, 0)).Height);
                Assert.True(b.Left >= 0 && b.Right <= panel.ClientSize.Width);
            });
            var overlap = new List<string>();
            MainForm.OverlappingSiblings(panel, overlap, WindowFitTests.OwnVisible);
            Assert.Empty(overlap);
            Assert.Equal(advanced, buttons[0].AccessibleDescription!.Contains("1.8 GB", StringComparison.Ordinal));
        }
        Assert.Contains("Setup pending", buttons[3].AccessibleDescription);
        Assert.Contains("Inactive", buttons[3].AccessibleDescription);
        Assert.Empty(opened);
        foreach (var button in buttons) button.PerformClick();
        Assert.Equal([SuiteArea.Memory, SuiteArea.Processes, SuiteArea.Services, SuiteArea.Storage], opened);
    }

    [Fact]
    public void StatusAndRecentActivityReplaceOldInformationWithoutRebuildingTheTiles()
    {
        using var panel = new OverviewPanel(x => x, _ => { }) { Size = new Size(880, 540), Visible = true };
        var before = Example(false) with { Attention = "Memory pressure is rising." };
        panel.Display(before, StorageOverviewText.Unavailable);
        var cards = panel.Controls.OfType<Button>().ToArray();
        Assert.Contains("Memory pressure", panel.AttentionText);
        Assert.Contains("420 MB", panel.RecentText);
        panel.Display(before with { Attention = null, Recent = null }, StorageOverviewText.Unavailable);
        Assert.DoesNotContain("Memory pressure", panel.AttentionText);
        Assert.DoesNotContain("420 MB", panel.RecentText);
        Assert.Equal(cards, panel.Controls.OfType<Button>().ToArray());
    }

    [Fact]
    public async Task OnboardingReadsOnlyTheSavedStepOncePerSetupVisit()
    {
        var store = new FakeStatusStore();
        var cache = new StorageOverviewCache(() => store);
        Assert.Equal(0, store.Loads);
        Assert.Equal("Setup pending", (await cache.Read()).Reading);
        Assert.Equal("Setup pending", (await cache.Read()).Reading);
        Assert.Equal(1, store.Loads);
        store.Step = StorageStep.Confirmed;
        cache.Invalidate();
        Assert.Equal("Setup complete", (await cache.Read()).Reading);
        Assert.Equal(2, store.Loads);
        store.LoadFailed = true;
        cache.Invalidate();
        Assert.Equal(StorageOverviewText.Unavailable, await cache.Read());
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task UnavailableAccountsAndReadErrorsNeverLookLikeNewSetup()
    {
        var store = new FakeStatusStore { AccountUnavailable = true };
        Assert.Equal(StorageOverviewText.Unavailable, await new StorageOverviewCache(() => store).Read());
        Assert.Equal(0, store.Loads);
        var failed = new StorageOverviewCache(() => throw new IOException("example"));
        Assert.Equal(StorageOverviewText.Unavailable, await failed.Read());
        Assert.Equal("Review pending", StorageOverviewText.Of(StorageStep.Review).Reading);
        Assert.Equal("Setup in progress", StorageOverviewText.Of(StorageStep.Environment).Reading);
    }

    private sealed class FakeStatusStore : IStorageStore
    {
        public bool AccountUnavailable { get; init; }
        public bool LoadFailed { get; set; }
        public int Loads { get; private set; }
        public int Saves { get; private set; }
        public StorageStep Step { get; set; } = StorageStep.Welcome;
        public StorageBaseline Load() { Loads++; return new() { Step = Step }; }
        public bool Save(StorageBaseline state) { Saves++; return false; }
    }
}
