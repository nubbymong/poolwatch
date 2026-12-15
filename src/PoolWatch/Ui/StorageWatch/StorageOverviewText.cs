using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.Ui.StorageWatch;

/// <summary>Only generic progress leaves the reader. No app names, paths or inventory are retained.</summary>
internal sealed record StorageOverviewText(string Reading, string Detail)
{
    public static readonly StorageOverviewText Unavailable = new("Status unavailable", "Open Storage Watch to check setup.");
    public static readonly StorageOverviewText Loading = new("Reading setup status", "Checking your saved progress.");

    public static StorageOverviewText Of(StorageStep step) => step switch
    {
        StorageStep.Welcome => new("Setup pending", "Start when you’re ready."),
        StorageStep.Confirmed => new("Setup complete", "View your saved results."),
        StorageStep.Review or StorageStep.InstalledApps => new("Review pending", "Your results are ready to review."),
        _ => new("Setup in progress", "Continue where you left off.")
    };
}

/// <summary>Accessed from the UI thread. Read the same protected checkpoint as the wizard once, off that thread.</summary>
internal sealed class StorageOverviewCache(Func<IStorageStore> create)
{
    private Task<StorageOverviewText>? _read;
    public void Invalidate() => _read = null;
    public Task<StorageOverviewText> Read() => _read ??= Task.Run(() =>
    {
        try
        {
            var store = create();
            if (store.AccountUnavailable) return StorageOverviewText.Unavailable;
            var step = store.Load().Step;
            return store.LoadFailed ? StorageOverviewText.Unavailable : StorageOverviewText.Of(step);
        }
        catch (Exception) { return StorageOverviewText.Unavailable; }
    });
}
