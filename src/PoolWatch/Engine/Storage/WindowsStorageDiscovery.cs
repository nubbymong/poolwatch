using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Text;
using PoolWatch.Core.Storage;

namespace PoolWatch.Engine.Storage;

internal interface IStorageDiscovery
{
    Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token);
    Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token);
}

internal sealed class WindowsStorageDiscovery : IStorageDiscovery
{
    private const int InventoryLimit = 32;
    private const int ManifestBytes = 64 * 1024;
    private static readonly StorageDiscoveryGate ProcessGate = new();
    private readonly IStorageDiscoveryReads _reads;
    private readonly Func<StorageDiscoveryBudget, StorageInstallationCatalogue?> _catalogue;
    private readonly StorageDiscoveryGate _gate;
    private readonly TimeSpan _timeout;

    public WindowsStorageDiscovery() :
        this(new WindowsStorageDiscoveryReads(), StorageInstallationCatalogue.LoadDeployed, ProcessGate, TimeSpan.FromSeconds(4)) { }

    internal WindowsStorageDiscovery(IStorageDiscoveryReads reads, Func<StorageDiscoveryBudget, StorageInstallationCatalogue?> catalogue,
        StorageDiscoveryGate gate, TimeSpan timeout)
    {
        _reads = reads;
        _catalogue = catalogue;
        _gate = gate;
        _timeout = timeout;
    }

    public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token)
    {
        var drives = new Observations<DriveFact>(26);
        var linux = new Observations<LinuxFact>(32);
        return Capture(budget =>
        {
            foreach (var drive in _reads.FixedDrives(budget))
            {
                budget.Check();
                drives.Add(drive.Drive, drive with
                {
                    Label = Text(drive.Label, 100) ?? "",
                    FileSystem = Text(drive.FileSystem, 32) ?? "Unknown"
                }, budget);
            }
            foreach (var registration in _reads.WslRegistrations(budget))
            {
                budget.Check();
                if (Text(registration.Name, 100) is not { } name) continue;
                string type = registration.Version switch { 1 => "WSL 1", 2 => "WSL 2", _ => "Unknown" };
                linux.Add(name, new(name, type, "Unknown"), budget);
            }
        }, partial => new StorageEnvironment(drives.Copy(), linux.Copy(), partial), token);
    }

    public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token)
    {
        var found = new Observations<Match>(InventoryLimit, Combine);
        return Capture(budget =>
        {
            if (_catalogue(budget) is not { } catalogue)
            {
                budget.Incomplete();
                return;
            }

            void Add(StorageInstallationRule rule, string target, params TimelineFact[] evidence)
            {
                budget.Check();
                var variant = catalogue.Variants.Single(v => v.Id == rule.Variant);
                var match = new Match(variant, target, rule.Method, evidence);
                found.Add(rule.Variant + "|" + target, match, budget);
            }

            foreach (var rule in catalogue.Rules.Where(r => r.Kind == "windowsPackage"))
            {
                budget.Check();
                foreach (var package in _reads.RegisteredPackages(rule.Identity, budget))
                {
                    budget.Check();
                    if (!FamilyMatches(package.FullName, rule.Identity) ||
                        !StorageDiscoveryPath.Child(package.Location, rule.Target, out string target)) continue;
                    if (_reads.FileAt(target, budget) is not { } file) continue;
                    Add(rule, target, new("WindowsPackage", null), new("PackageDate", package.PackageDate), new("TargetCreated", file.Created));
                }
            }

            foreach (var rule in catalogue.Rules.Where(r => r.Kind == "nativeTarget"))
            {
                budget.Check();
                if (StorageDiscoveryPath.Child(_reads.KnownFolder(rule.Identity), rule.Target, out string target) &&
                    _reads.FileAt(target, budget) is { } file)
                    Add(rule, target, new TimelineFact("TargetCreated", file.Created));
            }

            var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in _reads.NpmPrefixes(budget))
            {
                budget.Check();
                if (!StorageDiscoveryPath.Full(raw, out string prefix) || !prefixes.Add(prefix)) continue;
                foreach (var rule in catalogue.Rules.Where(r => r.Kind == "globalPackage"))
                {
                    budget.Check();
                    string relativeRoot = @"node_modules\" + rule.Identity.Replace('/', '\\');
                    if (!StorageDiscoveryPath.Child(prefix, relativeRoot, out string packageRoot) ||
                        !StorageDiscoveryPath.Child(packageRoot, "package.json", out string manifest)) continue;
                    if (_reads.FileAt(manifest, budget, ManifestBytes)?.Content is not { } bytes) continue;
                    if (!StorageInstallationCatalogue.TryManifestTarget(bytes, rule, ManifestBytes, out string? bin))
                    {
                        budget.Incomplete();
                        continue;
                    }
                    if (!StorageDiscoveryPath.Child(packageRoot, bin, out string target) ||
                        _reads.FileAt(target, budget) is not { } file) continue;
                    Add(rule, target, new("GlobalPackage", null), new("TargetCreated", file.Created));
                }
            }

            var entryRules = catalogue.Rules.Where(r => r.Kind == "windowsEntry").ToArray();
            var names = entryRules.Select(r => r.Identity).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _reads.UninstallEntries(names, budget))
            {
                budget.Check();
                foreach (var rule in entryRules)
                {
                    if (!Equal(entry.Name, rule.Identity) || !rule.Issuers!.Contains(entry.Publisher, StringComparer.OrdinalIgnoreCase) ||
                        !StorageDiscoveryPath.Child(entry.Location, rule.Target, out string target) ||
                        _reads.FileAt(target, budget) is not { } file) continue;
                    DateOnly? date = DateOnly.TryParseExact(entry.InstallDate, "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var registered) ? registered : null;
                    Add(rule, target, new("WindowsEntry", null), new("RegistrationDate", date), new("TargetCreated", file.Created));
                }
            }
        }, partial => new InstallationInventory(Rows(found.Copy()), partial), token);
    }

    private async Task<T> Capture<T>(Action<StorageDiscoveryBudget> read, Func<bool, T> result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Native metadata calls may outlast the deadline. Keep the slot until the worker actually exits.
        if (!_gate.TryEnter()) return result(true);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_timeout);
        var budget = new StorageDiscoveryBudget(deadline.Token);
        Task worker = Task.Run(() =>
        {
            try
            {
                budget.Check();
                read(budget);
            }
            catch (OperationCanceledException) when (budget.Token.IsCancellationRequested) { }
            catch (Exception ex) when (StorageDiscoveryBudget.ReadFailure(ex)) { budget.Incomplete(); }
            finally { _gate.Leave(); }
        });
        try
        {
            await worker.WaitAsync(budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (budget.Token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        return result(budget.Partial || budget.Token.IsCancellationRequested);
    }

    private static bool FamilyMatches(string fullName, string family)
    {
        string[] parts = fullName.Split('_');
        return parts.Length == 5 && parts[3].Length == 0 && Version.TryParse(parts[1], out var version) &&
            version.Revision >= 0 && Equal(parts[0] + "_" + parts[4], family);
    }

    private static bool Equal(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    internal static string? Text(string? value, int limit)
    {
        if (value is null || value.Length > limit) return null;
        value = value.Trim();
        if (value.Length == 0) return null;
        foreach (Rune rune in value.EnumerateRunes())
            if (rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return null;
        return value;
    }

    private sealed record Match(StorageInstallationVariant Variant, string Target, string Method, TimelineFact[] Evidence);

    private static Match Combine(Match left, Match right) => left with
    {
        Method = left.Method == "Unknown" ? right.Method : left.Method,
        Evidence = [.. left.Evidence.Concat(right.Evidence).Distinct()]
    };

    private static Installation[] Rows(Match[] matches) =>
        matches.OrderBy(m => m.Variant.Id, StringComparer.Ordinal).ThenBy(m => m.Target, StringComparer.OrdinalIgnoreCase)
            .Select((m, i) =>
            {
                bool npm = m.Method == "npm";
                var evidence = m.Evidence.GroupBy(e => e.Kind, StringComparer.Ordinal).Select(group =>
                {
                    if (group.Key is "WindowsEntry" or "WindowsPackage" or "GlobalPackage") return new TimelineFact(group.Key, null);
                    var dates = group.Select(e => e.Date).Where(IsPlausibleDate).Distinct().Take(2).ToArray();
                    // A registry view can repeat a clue. Conflicting values give no usable date for that kind.
                    return new TimelineFact(group.Key, dates.Length == 1 ? dates[0] : null);
                }).Where(e => e.Date.HasValue || e.Kind is "WindowsEntry" or "WindowsPackage" or "GlobalPackage" ||
                    e.Kind == "TargetCreated" && m.Evidence.Length == 1).ToArray();
                return new Installation(FormattableString.Invariant($"i{i + 1:000}"), m.Variant.Id, m.Variant.Product,
                    m.Variant.Label, m.Method, m.Target[..2],
                    npm ? MethodEvidence.Likely : MethodEvidence.Unknown, evidence);
            }).ToArray();

    private static bool IsPlausibleDate(DateOnly? date) => date is { } day && day.Year >= 1990 &&
        day <= DateOnly.FromDateTime(DateTime.UtcNow);

    private sealed class Observations<T>(int capacity, Func<T, T, T>? combine = null)
    {
        private readonly Dictionary<string, T> _items = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string key, T item, StorageDiscoveryBudget budget)
        {
            lock (_items)
            {
                if (_items.TryGetValue(key, out var previous))
                {
                    if (combine is not null) _items[key] = combine(previous, item);
                }
                else if (_items.Count < capacity) _items.Add(key, item);
                else budget.Incomplete();
            }
        }

        public T[] Copy()
        {
            lock (_items) return [.. _items.Values];
        }
    }
}

internal interface IStorageDiscoveryReads
{
    IEnumerable<DriveFact> FixedDrives(StorageDiscoveryBudget budget);
    IEnumerable<LinuxRegistration> WslRegistrations(StorageDiscoveryBudget budget);
    IEnumerable<UninstallRegistration> UninstallEntries(IReadOnlySet<string> selectedNames, StorageDiscoveryBudget budget);
    IEnumerable<PackagedRegistration> RegisteredPackages(string family, StorageDiscoveryBudget budget);
    IEnumerable<string> NpmPrefixes(StorageDiscoveryBudget budget);
    string? KnownFolder(string key);
    StorageDiscoveryFile? FileAt(string path, StorageDiscoveryBudget budget, int maxBytes = 0);
}

internal sealed class StorageDiscoveryBudget(CancellationToken token)
{
    private int _partial;
    public CancellationToken Token { get; } = token;
    public bool Partial => Volatile.Read(ref _partial) != 0;
    public void Check() => Token.ThrowIfCancellationRequested();
    public void Incomplete() => Volatile.Write(ref _partial, 1);

    internal static bool ReadFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException or Win32Exception;
}

internal sealed class StorageDiscoveryGate
{
    private int _busy;
    public bool TryEnter() => Interlocked.CompareExchange(ref _busy, 1, 0) == 0;
    public void Leave() => Volatile.Write(ref _busy, 0);
}

internal sealed record LinuxRegistration(string Name, int? Version);
internal sealed record UninstallRegistration(string Name, string Publisher, string? Location, string? InstallDate);
internal sealed record PackagedRegistration(string FullName, string? Location, DateOnly? PackageDate = null);
internal sealed record StorageDiscoveryFile(DateOnly? Created, byte[]? Content = null);
