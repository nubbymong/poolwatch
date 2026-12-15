using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Setup;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Setup;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage.Preparation;

internal sealed record PreparationHarnessDisplay(string Id, string DisplayName, string? TemporaryBehaviour, HarnessEvidence Evidence);

/// <summary>Connects the preparation runner to the approved local Windows metadata sources.</summary>
internal sealed partial class WindowsPreparationWork(
    Func<CancellationToken, StorageInstallationCatalogue?> loadCatalogue,
    Func<PreparationLocations> locate,
    Func<EnvironmentFacts?> facts,
    IPreparationVolumeSource volumes,
    Func<IReadOnlyDictionary<char, string?>, (IDirectorySource Directories, IPreparationMetadataSource Metadata)> sources) : IPreparationWork
{
    private sealed record Binding(RootPlan Plan, PreparedLocation Location);

    private sealed record Pinned(StorageInstallationCatalogue Catalogue, PreparationLocations Policy,
        IReadOnlyDictionary<PreparationBase, string?> Bases, IReadOnlyDictionary<char, string?> Devices,
        Dictionary<string, Binding> Roots, Sizer Sizer, IPreparationMetadataSource Metadata);

    private Pinned? pinned;

    public WindowsPreparationWork(AppPaths paths, Func<EnvironmentFacts?> facts) :
        this(stop => StorageCatalogueUpdates.LoadActive(paths, new StorageDiscoveryBudget(stop)), PreparationLocations.Current,
            facts, WindowsPreparationVolumeSource.Instance, devices =>
            {
                var source = new Enumerator(new BoundNative(devices));
                return (source, source);
            })
    { }

    public PreparationScope? Pin(CancellationToken stop)
    {
        Volatile.Write(ref pinned, null);
        stop.ThrowIfCancellationRequested();
        if (loadCatalogue(stop) is not { Preparation: { } section } catalogue) return null;
        stop.ThrowIfCancellationRequested();
        var policy = locate();
        var devices = new Dictionary<char, string?>();
        var bases = Enum.GetValues<PreparationBase>().ToDictionary(kind => kind, policy.Base);
        foreach (string? path in bases.Values)
            if (path is not null) Device(Drive(path));
        var locations = policy.Build(section.Roots, Device);
        var selected = locations.Values.Where(location => location.Rule.Purpose != PreparationPurpose.Marker &&
            (location.Rule.Base != PreparationBase.ApprovedCacheOverride || location.OverrideConfigured))
            .Select(location => new Binding(Plan(location.Rule), location))
            .OrderBy(binding => binding.Plan.Phase).ThenBy(binding => binding.Plan.Id, StringComparer.Ordinal).ToArray();
        var plan = selected.Select(binding => binding.Plan).ToArray();
        var hash = ScopeHash(catalogue, bases, devices, locations, plan);
        var source = sources(devices);
        var snapshot = new Pinned(catalogue, policy, bases, devices,
            selected.ToDictionary(binding => binding.Plan.Id, StringComparer.Ordinal), new Sizer(source.Directories), source.Metadata);
        stop.ThrowIfCancellationRequested();
        Volatile.Write(ref pinned, snapshot);
        return new(section.Revision, section.Digest, hash, plan);

        string? Device(char letter)
        {
            if (devices.TryGetValue(letter, out var known)) return known;
            stop.ThrowIfCancellationRequested();
            string? observed = volumes.DriveMapping(letter);
            stop.ThrowIfCancellationRequested();
            if (VolumeClassifier.FixedDeviceRoot(observed) is null) observed = null;
            devices.Add(letter, observed);
            return observed;
        }
    }

    // Keep the production walk at the direct tier until deeper reads have passed
    // the busy-machine performance gate. Catalogue updates cannot raise this ceiling.
    private const int ApprovedDepth = 1;

    private static RootPlan Plan(PreparationRoot rule) => new(rule.Id, rule.Purpose switch
    {
        PreparationPurpose.WindowsTemporary or PreparationPurpose.ToolTemporary => PreparationPhase.Temporary,
        PreparationPurpose.Repository => PreparationPhase.Markers,
        _ => PreparationPhase.Caches
    }, Math.Min(ApprovedDepth, rule.MaxDepth), rule.Purpose.ToString())
    {
        HarnessId = rule.HarnessId,
        SharedStore = rule.SharedStore,
        Bounded = rule.Tier == PreparationTier.Bounded
    };

    private static string ScopeHash(StorageInstallationCatalogue catalogue, IReadOnlyDictionary<PreparationBase, string?> bases,
        IReadOnlyDictionary<char, string?> devices, Dictionary<string, PreparedLocation> locations, RootPlan[] plan)
    {
        // Canonical order makes a restart independent of enumeration and dictionary iteration order.
        var projection = new
        {
            Format = 1,
            catalogue.Revision,
            Rules = catalogue.Rules.OrderBy(rule => rule.Variant, StringComparer.Ordinal).ThenBy(rule => rule.Kind, StringComparer.Ordinal)
                .ThenBy(rule => rule.Identity, StringComparer.Ordinal).ThenBy(rule => rule.Target, StringComparer.Ordinal),
            Bases = bases.OrderBy(pair => pair.Key),
            Devices = devices.OrderBy(pair => pair.Key),
            Locations = locations.Values.OrderBy(location => location.Rule.Id, StringComparer.Ordinal),
            Plan = plan
        };
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(projection)));
    }

    public PreparationMachineFacts Drives(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var cached = facts();
        DateTime now = DateTime.UtcNow;
        if (cached is not null && (cached.ScannedUtc > now || now - cached.ScannedUtc > EnvironmentProbe.StaleAfter ||
            !cached.Build.AsSpan().StartsWith(Environment.OSVersion.Version.Build.ToString() + ".", StringComparison.Ordinal)))
            cached = null;
        var measured = new MachineFacts(volumes).Read(cached, stop);
        if (Volatile.Read(ref pinned)?.Bases.GetValueOrDefault(PreparationBase.SystemRoot) is not { } windows)
            return measured;
        return measured with { Volumes = measured.Volumes.Select(volume =>
            volume with { WindowsSystem = volume.DriveLetter == Drive(windows) }).ToArray() };
    }

    public HarnessFact[] Harnesses(Budget budget, CancellationToken stop)
    {
        if (Volatile.Read(ref pinned) is not { } state) return [];
        // The setup cache's display names have no installation variant or matching source identity.
        return new HarnessDetector(state.Metadata).Detect(state.Catalogue, ApprovedBase, EmptyVariants, budget, stop);

        string? ApprovedBase(PreparationBase kind) => state.Bases.GetValueOrDefault(kind) is { } path &&
            CurrentDevice(state, Drive(path)) ? path : null;
    }

    private static readonly IReadOnlySet<string> EmptyVariants = new HashSet<string>(StringComparer.Ordinal);

    private bool CurrentDevice(Pinned state, char letter) => state.Devices.GetValueOrDefault(letter) is { } expected &&
        string.Equals(expected, volumes.DriveMapping(letter), StringComparison.OrdinalIgnoreCase);

    private static char Drive(string path) => char.ToUpperInvariant(path[0]);

    private sealed class BoundNative(IReadOnlyDictionary<char, string?> devices) : IDirectoryEnumerationNative
    {
        private readonly DirectoryEnumeration native = new();

        public string? FixedVolume(string drive)
        {
            string? actual = native.FixedVolume(drive);
            return actual is not null && devices.GetValueOrDefault(char.ToUpperInvariant(drive[0])) is { } expected &&
                actual.Equals(expected, StringComparison.OrdinalIgnoreCase) ? actual : null;
        }

        public SafeFileHandle OpenDirectory(ReadOnlySpan<char> name, SafeFileHandle? parent, uint access, uint share,
            uint options, uint attributes, out int error) => native.OpenDirectory(name, parent, access, share, options, attributes, out error);

        public int ReadAttributes(SafeFileHandle directory, out FileAttributes attributes, out uint reparseTag) =>
            native.ReadAttributes(directory, out attributes, out reparseTag);

        public int ReadDirectory(SafeFileHandle directory, DirectoryInformation info, Span<byte> buffer) =>
            native.ReadDirectory(directory, info, buffer);

        public int ReadExact(SafeFileHandle directory, ReadOnlySpan<char> leaf, bool ids, Span<byte> buffer, out int written) =>
            native.ReadExact(directory, leaf, ids, buffer, out written);
    }
}
