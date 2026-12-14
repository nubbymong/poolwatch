using System.Net.Http;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Knowledge;

namespace PoolWatch.Engine.Storage;

internal enum StorageCatalogueUpdateOutcome { Installed, Current, Unavailable }

internal sealed record StorageCatalogueUpdateResult(StorageCatalogueUpdateOutcome Outcome, string? Revision);

internal interface IStorageCatalogueUpdates
{
    Task<StorageCatalogueUpdateResult> CheckAsync(CancellationToken stop);
}

/// <summary>Checks the public approval for one Storage Watch catalogue when the caller requests a check.</summary>
internal sealed class StorageCatalogueUpdates : IStorageCatalogueUpdates
{
    internal const string CacheName = "storage-knowledge.pack";
    private static ReadOnlySpan<byte> CacheTag => "PWK1"u8;
    private static readonly object CacheGate = new();

    private readonly record struct CacheRead(StorageInstallationCatalogue? Catalogue, (int DateNumber, int Sequence)? Floor,
        bool Missing = false)
    {
        public bool Blocked => !Missing && Floor is null;
    }

    private readonly KnowledgeFiles _files;
    private readonly Func<HttpMessageHandler> _newHandler;

    public StorageCatalogueUpdates(AppPaths paths)
        : this(paths, UpdateCheck.NewHandler, KnowledgeFiles.IsProtected) { }

    internal StorageCatalogueUpdates(AppPaths paths, Func<HttpMessageHandler> newHandler, Func<SafeFileHandle, bool> protectedEntry) =>
        (_files, _newHandler) = (new KnowledgeFiles(paths, protectedEntry), newHandler);

    public static StorageInstallationCatalogue? LoadActive(AppPaths paths, StorageDiscoveryBudget budget) =>
        new StorageCatalogueUpdates(paths).Current(budget);

    public StorageInstallationCatalogue? Current(StorageDiscoveryBudget budget)
    {
        var deployed = StorageInstallationCatalogue.LoadDeployed(budget);
        return Active(deployed, ReadCache(budget).Catalogue);
    }

    public async Task<StorageCatalogueUpdateResult> CheckAsync(CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(KnowledgeApproval.Timeout);
        var budget = new StorageDiscoveryBudget(deadline.Token);
        string? revision = null;
        try
        {
            var deployed = StorageInstallationCatalogue.LoadDeployed(budget);
            var known = ReadCache(budget);
            revision = Active(deployed, known.Catalogue)?.Revision;
            if (revision is null || known.Blocked) return new(StorageCatalogueUpdateOutcome.Unavailable, revision);

            budget.Check();
            // This handler never follows redirects or uses cookies or credentials. The invoker leaves the body unread.
            using var http = new HttpMessageInvoker(_newHandler(), disposeHandler: true);
            var response = await KnowledgeApproval.FetchAsync(http, KnowledgeKind.Storage, StorageInstallationCatalogue.MaxBytes, budget.Token)
                .ConfigureAwait(false);
            if (response.NoApproval) return new(StorageCatalogueUpdateOutcome.Current, revision);
            if (response.Bytes is not { } bytes || response.Digest is not { } digest ||
                StorageInstallationCatalogue.Parse(bytes) is not { } candidate)
                return new(StorageCatalogueUpdateOutcome.Unavailable, revision);

            return Promote(deployed, candidate, digest, bytes, budget);
        }
        catch (Exception error) when (KnowledgeFiles.ReadFailed(error) || error is HttpRequestException or OperationCanceledException)
        {
            return new(StorageCatalogueUpdateOutcome.Unavailable, revision);
        }
    }

    private static StorageInstallationCatalogue? Active(StorageInstallationCatalogue? deployed, StorageInstallationCatalogue? cached) =>
        cached is not null && (deployed is null || deployed.IsCompatibleSuccessor(cached)) ? cached : deployed;

    private StorageCatalogueUpdateResult Promote(StorageInstallationCatalogue? deployed, StorageInstallationCatalogue candidate,
        byte[] digest, byte[] bytes, StorageDiscoveryBudget budget)
    {
        // The tray is the only writer. Recheck after the network work so a slower check cannot undo a newer one.
        lock (CacheGate)
        {
            var known = ReadCache(budget);
            var active = Active(deployed, known.Catalogue);
            if (known.Blocked || active is null) return new(StorageCatalogueUpdateOutcome.Unavailable, active?.Revision);
            int comparison = candidate.Version.CompareTo(active.Version);
            int floorComparison = known.Floor is { } floor ? candidate.Version.CompareTo(floor) : 1;
            if (comparison == 0 && floorComparison >= 0) return new(StorageCatalogueUpdateOutcome.Current, active.Revision);
            if (comparison <= 0 || floorComparison <= 0 || (deployed is not null && !deployed.IsCompatibleSuccessor(candidate)) ||
                (known.Catalogue is { } cached && !cached.IsCompatibleSuccessor(candidate)))
                return new(StorageCatalogueUpdateOutcome.Unavailable, active.Revision);

            return _files.Save(CacheName, KnowledgePackFrame.Header(CacheTag, candidate.Version, digest), bytes, !known.Missing, budget.Token)
                ? new(StorageCatalogueUpdateOutcome.Installed, candidate.Revision)
                : new(StorageCatalogueUpdateOutcome.Unavailable, active.Revision);
        }
    }

    private CacheRead ReadCache(StorageDiscoveryBudget budget)
    {
        budget.Check();
        return _files.Read(CacheName, (handle, length) =>
        {
            var (body, floor) = KnowledgePackFrame.Read(handle, length, CacheTag, StorageInstallationCatalogue.MaxBytes,
                allowLegacy: true, stop: budget.Token);
            if (body is null) return new CacheRead(null, floor);
            var catalogue = StorageInstallationCatalogue.Parse(body);
            if (floor is { } accepted) return new CacheRead(catalogue?.Version == accepted ? catalogue : null, floor);
            if (catalogue is not null) return new CacheRead(catalogue, catalogue.Version);

            // Older frames contain only a digest and JSON. Preserve a checked revision when its parser is obsolete.
            using var legacy = JsonDocument.Parse(body, KnowledgeApproval.StrictJson);
            return KnowledgeBase.TryRevision(KnowledgeApproval.Text(legacy.RootElement, "revision"), out var legacyFloor)
                ? new CacheRead(null, legacyFloor) : default;
        }, new CacheRead(null, null, Missing: true));
    }
}
