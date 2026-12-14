using PoolWatch.Core.Storage;

namespace PoolWatch.Engine.Storage;

internal interface IStorageDiscovery
{
    Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token);
    Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token);
}

internal sealed class WindowsStorageDiscovery : IStorageDiscovery
{
    public WindowsStorageDiscovery() { }

    internal WindowsStorageDiscovery(IStorageDiscoveryReads reads, Func<StorageInstallationCatalogue?> catalogue,
        StorageDiscoveryGate gate, TimeSpan timeout) { }

    public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token) =>
        Task.FromResult(new StorageEnvironment([], [], false));

    public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token) =>
        Task.FromResult(new InstallationInventory([], false));
}

internal interface IStorageDiscoveryReads
{
    IEnumerable<DriveFact> FixedDrives(StorageDiscoveryBudget budget);
    IEnumerable<LinuxRegistration> WslRegistrations(StorageDiscoveryBudget budget);
    IEnumerable<UninstallRegistration> UninstallEntries(StorageDiscoveryBudget budget);
    IEnumerable<PackagedRegistration> RegisteredPackages(string family, StorageDiscoveryBudget budget);
    IEnumerable<string> NpmPrefixes(StorageDiscoveryBudget budget);
    string? KnownFolder(string key);
    StorageDiscoveryFile? FileAt(string path, StorageDiscoveryBudget budget, int maxBytes = 0);
}

internal sealed class StorageDiscoveryBudget { }
internal sealed class StorageDiscoveryGate { }

internal sealed record LinuxRegistration(string Name, int? Version);
internal sealed record UninstallRegistration(string Name, string Publisher, string? Location, string? InstallDate);
internal sealed record PackagedRegistration(string FullName, string? Location, DateOnly? PackageDate = null);
internal sealed record StorageDiscoveryFile(DateOnly? Created, byte[]? Content = null);

internal sealed class StorageInstallationCatalogue
{
    public static StorageInstallationCatalogue? LoadDeployed() => null;
}
