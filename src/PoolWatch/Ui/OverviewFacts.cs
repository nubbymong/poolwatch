using PoolWatch.Core.Detection;
using PoolWatch.Core.Services;
using PoolWatch.Engine.Changes;

namespace PoolWatch.Ui;

internal sealed record OverviewArea(string Reading, string Detail, string Guard, string? Extra = null, double? Usage = null);

internal sealed record OverviewFacts(OverviewArea Memory, OverviewArea Processes, OverviewArea Services, string? Attention, string? Recent);

/// <summary>Summarizes the existing background ledger read without retaining names, paths or raw error messages.</summary>
internal sealed record OverviewChanges(int Count, int Services, int StartupApps, int ScheduledTasks, bool ServicesIncomplete,
    (DateTime At, string Text)? Latest, bool MissingSource = false)
{
    public int? BadgeCount => MissingSource || ServicesIncomplete ? null : Count;
    public static OverviewChanges Unavailable { get; } = new(0, 0, 0, 0, true, null);

    public static OverviewChanges From(IReadOnlyList<ActiveChange> list)
    {
        int count = 0, services = 0, startup = 0, scheduled = 0;
        bool incomplete = false, missing = false;
        (DateTime At, string Text)? latest = null;
        foreach (var change in list)
        {
            if (change.Id.StartsWith("unread:", StringComparison.Ordinal))
            {
                missing = true;
                incomplete |= change.Id is "unread:services" or "unread:applied-changes";
                continue;
            }

            count++;
            switch (change.Kind)
            {
                case ChangeKind.Service: services++; break;
                case ChangeKind.StartupEntry: startup++; break;
                case ChangeKind.ScheduledTask: scheduled++; break;
            }

            if (change.ChangedUtc is { } at && (latest is null || at > latest.Value.At))
                latest = (at, RecentText(change.Kind));
        }

        return new(count, services, startup, scheduled, incomplete, latest, missing);
    }

    private static string RecentText(ChangeKind kind) => kind switch
    {
        ChangeKind.Service => "A service setting changed",
        ChangeKind.ScheduledTask => "A scheduled task changed",
        ChangeKind.StartupEntry => "A startup app setting changed",
        ChangeKind.Shortcut => "A shortcut was added",
        ChangeKind.RemovedClearTask => "A cache clear task was removed",
        _ => "A lasting change was recorded",
    };
}

internal sealed record OverviewSignals
{
    public RamNow? Ram { get; init; }
    public long? PoolBytes { get; init; }
    public long? PoolChange { get; init; }
    public bool ShortHistory { get; init; }
    public string? MemoryAlert { get; init; }
    public string AutoClear { get; init; } = "Automatic cache clear off";
    public string TokenProtection { get; init; } = "Token guard off";
    public bool TokenAlert { get; init; }
    public (DateTime At, string Text)? LastClear { get; init; }
    public (DateTime At, string Text)? LastIncident { get; init; }
    public double? CpuFraction { get; init; }
    public bool HasProcessWindow { get; init; }
    public IReadOnlyList<HeavyProcess> BusyProcesses { get; init; } = [];
    public bool ProfileWaiting { get; init; }
    public bool ProfileConfigured { get; init; }
}

internal static partial class OverviewReader
{
    internal static OverviewFacts Build(OverviewSignals signals, OverviewChanges? changes, bool advanced, DateTime nowUtc)
    {
        var recent = Newer(Newer(signals.LastIncident, signals.LastClear), changes?.Latest);
        string? attention = signals.MemoryAlert ?? (signals.TokenAlert ? "Token protection needs attention" : null);
        string? activity = recent is { } item ? ActivityText(item, nowUtc)
            : changes is null ? "Reading change history"
            : changes.BadgeCount is null ? "Some activity history is unavailable" : null;
        return new(Memory(signals, advanced, nowUtc), Processes(signals, advanced), Services(signals, changes, advanced),
            attention, activity);
    }

    private static OverviewArea Memory(OverviewSignals signals, bool advanced, DateTime nowUtc)
    {
        double? usage = null;
        string reading = "Measuring memory";
        if (signals.Ram is { Total: > 0, InUse: >= 0 } ram && ram.InUse <= ram.Total)
        {
            usage = (double)ram.InUse / ram.Total;
            reading = $"{Fmt.Bytes(ram.InUse)} of {Fmt.Bytes(ram.Total)} in use";
        }
        string detail = signals.MemoryAlert ?? (signals.PoolChange switch
        {
            > 0 => $"Kernel pool up {Fmt.Bytes(signals.PoolChange.Value)} in 10 min",
            < 0 => $"Kernel pool down {Fmt.Bytes(-signals.PoolChange.Value)} in 10 min",
            0 => "Kernel pool steady over 10 min",
            null when signals.ShortHistory && signals.PoolBytes is { } current => $"Kernel pool {Fmt.Bytes(current)}",
            null => "Building kernel pool history",
        });
        string clear = signals.AutoClear;
        if (signals.LastClear is { } last)
            clear += $" · last {LocalTime(last.At, nowUtc)}";
        var extra = advanced && signals.PoolBytes is { } pool ? $"Kernel pool {Fmt.Bytes(pool)}" : null;
        return new(reading, detail, $"{clear}\n{signals.TokenProtection}", extra == detail ? null : extra, usage);
    }

    private static OverviewArea Processes(OverviewSignals signals, bool advanced)
    {
        double? usage = signals.CpuFraction is >= 0 and <= 1 ? signals.CpuFraction : null;
        string reading = usage is { } cpu ? $"{cpu:P0} CPU in use" : "Measuring activity";
        int busy = signals.BusyProcesses.Count;
        string detail = busy > TaskRows.ProcessLimit ? $"{busy} busy processes · showing the top {TaskRows.ProcessLimit}"
            : busy > 0 ? $"{busy} busy background {(busy == 1 ? "process" : "processes")} over 30 min"
            : signals.HasProcessWindow ? TaskRows.Quiet : TaskRows.Collecting;
        string? extra = advanced && busy > 0 ? $"Busiest averaged {signals.BusyProcesses[0].Cores:0.00} CPU cores" : null;
        return new(reading, detail, "End a process after confirmation", extra, usage);
    }

    private static OverviewArea Services(OverviewSignals signals, OverviewChanges? changes, bool advanced)
    {
        string guard = signals.ProfileWaiting ? "Service profile pending"
            : signals.ProfileConfigured ? "Service profile set for app start"
            : "Changes require your approval";
        if (changes is null)
            return new("Waiting for change history", "Services, startup apps and scheduled tasks", guard);

        int serviceChanges = changes.Services + changes.StartupApps + changes.ScheduledTasks;
        string reading = serviceChanges == 0 && changes.ServicesIncomplete ? "Change history unavailable"
            : serviceChanges == 1 ? "1 recorded change" : $"{serviceChanges} recorded changes";
        string detail = changes.ServicesIncomplete ? "Service or startup history incomplete" :
            serviceChanges == 0 ? "No recorded service or startup changes" : "Services, startup apps and scheduled tasks";
        static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
        string? extra = advanced && serviceChanges > 0 ? string.Join(" · ",
            Count(changes.Services, "service"), Count(changes.StartupApps, "startup app"), Count(changes.ScheduledTasks, "task")) : null;
        return new(reading, detail, guard, extra);
    }

    private static string ActivityText((DateTime At, string Text) activity, DateTime nowUtc) =>
        $"{activity.Text} · {LocalTime(activity.At, nowUtc)}";

    private static string LocalTime(DateTime at, DateTime nowUtc)
    {
        var localTime = at.ToLocalTime();
        return localTime.ToString(localTime.Date == nowUtc.ToLocalTime().Date ? "t" : "g");
    }

    private static (DateTime At, string Text)? Newer((DateTime At, string Text)? first, (DateTime At, string Text)? second) =>
        second is { } candidate && (first is null || candidate.At > first.Value.At) ? second : first;
}
