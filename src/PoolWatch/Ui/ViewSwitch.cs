namespace PoolWatch.Ui;

/// <summary>The saved detail preference is independent of the area. Startup and processes reuse the
/// same list, with different filters and actions. Only Memory has a simple and a detailed graph.</summary>
internal readonly record struct SuiteView(SuiteArea Area, bool Advanced, bool Startup = false)
{
    public bool Processes => Area == SuiteArea.Processes;
    public bool ShowsGraph => Area == SuiteArea.Memory;
    public bool ShowsDetails => (ShowsGraph && Advanced) || Area is SuiteArea.Services or SuiteArea.Processes;
    public int PageIndex => Area switch
    {
        SuiteArea.Services when !Startup => 1,
        SuiteArea.Services or SuiteArea.Processes => 2,
        _ => 0,
    };
}

/// <summary>One layout followed by one read of the destination. No intermediate tab selection or
/// programmatic switch can start a read on the page being left.</summary>
internal sealed class ViewSwitch(Action<Action> layOutOnce, Action<SuiteView> arrange, Action read)
{
    public SuiteView Current { get; private set; } = new(SuiteArea.Overview, false);
    public bool Advanced => Current.Advanced;

    public void Show(bool advanced) => Display(Current with { Advanced = advanced });

    public void ShowMemory(bool advanced) => Display(new SuiteView(SuiteArea.Memory, advanced));

    public void Open(SuiteArea area, bool startup = false)
    {
        if (area is SuiteArea.Storage or SuiteArea.Changes or SuiteArea.Settings)
            throw new ArgumentOutOfRangeException(nameof(area), "This command opens its own window.");
        Display(new SuiteView(area, Advanced, area == SuiteArea.Services && startup));
    }

    public void FollowSuggestion(int tab)
    {
        if (tab is 1 or 2) Open(SuiteArea.Services, startup: tab == 2);
        else ShowAdvanced(0);
    }

    // The setup guide and existing suggestions refer to the three detail panels by number.
    public void ShowAdvanced(int tab) => Display(Math.Clamp(tab, 0, 2) switch
    {
        1 => new(SuiteArea.Services, true),
        2 => new(SuiteArea.Services, true, Startup: true),
        _ => new(SuiteArea.Memory, true),
    });

    private void Display(SuiteView next)
    {
        layOutOnce(() =>
        {
            Current = next;
            arrange(next);
        });
        read();
    }
}
