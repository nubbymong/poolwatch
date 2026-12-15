using PoolWatch.Ui;

namespace PoolWatch.AppTests;

public class SuiteNavigationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VisitingOtherAreasKeepsTheMemoryPreferenceAndRefreshesOnlyTheChosenPage(bool advanced)
    {
        var operations = new List<string>();
        var view = new ViewSwitch(work => { operations.Add("layout"); work(); },
            route => operations.Add(route.Area.ToString()), () => operations.Add("read"));
        view.Show(advanced);
        operations.Clear();
        view.Open(SuiteArea.Processes);
        Assert.Equal(["layout", "Processes", "read"], operations);
        Assert.True(view.Current.Processes);
        Assert.Equal(2, view.Current.PageIndex);
        view.Open(SuiteArea.Services, startup: true);
        Assert.Equal(2, view.Current.PageIndex);
        Assert.False(view.Current.Processes);
        Assert.Equal(SuiteArea.Services, view.Current.Area);
        view.Open(SuiteArea.Overview);
        Assert.False(view.Current.ShowsGraph);
        view.Open(SuiteArea.Reports);
        Assert.False(view.Current.ShowsGraph);
        view.Open(SuiteArea.Memory);
        Assert.Equal(advanced, view.Advanced);
        Assert.True(view.Current.ShowsGraph);
        Assert.Equal(advanced, view.Current.ShowsDetails);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OpeningServicesFromASuggestionLeavesSimpleInPlace(int index)
    {
        var view = new ViewSwitch(change => change(), _ => { }, () => { });
        view.FollowSuggestion(index);
        Assert.Equal(SuiteArea.Services, view.Current.Area);
        Assert.Equal(index, view.Current.PageIndex);
        view.Open(SuiteArea.Memory);
        Assert.False(view.Advanced);
    }

    [Fact]
    public void AdvancedChoiceAndNotificationNavigationDoNotChangeTheTaskScopeByAccident()
    {
        var view = new ViewSwitch(change => change(), _ => { }, () => { });
        view.Open(SuiteArea.Processes);
        view.Show(true);
        Assert.True(view.Current.Processes);
        view.Show(false);
        Assert.True(view.Current.Processes);
        view.Open(SuiteArea.Memory);
        Assert.False(view.Advanced);
        Assert.False(view.Current.Processes);
        Assert.False(view.Current.ShowsDetails);
        view.ShowAdvanced(2);
        Assert.Equal(SuiteArea.Services, view.Current.Area);
        Assert.True(view.Current.Startup);
        view.Open(SuiteArea.Services);
        Assert.Equal(1, view.Current.PageIndex);
    }
}
