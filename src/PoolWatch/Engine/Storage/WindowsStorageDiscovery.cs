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
    private const int TotalManifestBytes = 2 * 1024 * 1024;
    private static readonly StorageDiscoveryGate ProcessGate = new();
    private readonly IStorageDiscoveryReads _reads;
    private readonly Func<StorageDiscoveryBudget, StorageInstallationCatalogue?> _catalogue;
    private readonly StorageDiscoveryGate _gate;
    private readonly TimeSpan _timeout;
    private readonly Func<bool>? _isInteractiveAccount;

    public WindowsStorageDiscovery(AppPaths paths) :
        this(new WindowsStorageDiscoveryReads(), budget => StorageCatalogueUpdates.LoadActive(paths, budget),
            ProcessGate, TimeSpan.FromSeconds(4), WindowsStorageDiscoveryReads.IsInteractiveAccount) { }

    internal WindowsStorageDiscovery(IStorageDiscoveryReads reads, Func<StorageDiscoveryBudget, StorageInstallationCatalogue?> catalogue,
        StorageDiscoveryGate gate, TimeSpan timeout, Func<bool>? isInteractiveAccount = null)
    {
        _reads = reads;
        _catalogue = catalogue;
        _gate = gate;
        _timeout = timeout;
        _isInteractiveAccount = isInteractiveAccount;
    }

    public Task<StorageEnvironment> ReadEnvironmentAsync(CancellationToken token)
    {
        var drives = new Observations<DriveFact>(26);
        var linux = new Observations<LinuxFact>(StorageSnapshot.MaxRows);
        string? windowsDrive = null;
        StorageInstallationCatalogue? observedCatalogue = null;
        return Capture(budget =>
        {
            budget.Check();
            // Use the Windows directory of the running OS. Keep only its root, in memory, for this check.
            if (StorageDiscoveryPath.Full(_reads.WindowsDirectory, out string directory) && directory.Length > 3)
                Volatile.Write(ref windowsDrive, directory[..2]);
            foreach (var drive in _reads.FixedDrives(budget))
            {
                budget.Check();
                drives.Add(drive.Drive, drive with
                {
                    Label = Text(drive.Label, 100) ?? "",
                    FileSystem = Text(drive.FileSystem, 32) ?? "Unknown"
                }, budget);
            }
            if (_catalogue(budget) is not { } catalogue)
            {
                budget.Incomplete();
                return;
            }

            Volatile.Write(ref observedCatalogue, catalogue);
            foreach (var registration in _reads.WslRegistrations(budget))
            {
                budget.Check();
                if (Text(registration.Name, 100) is not { } name) continue;
                string type = catalogue.Knowledge.WslType(registration.Version);
                linux.Add(name, new(name, type, "Unknown"), budget);
            }
        }, partial =>
        {
            var catalogue = Volatile.Read(ref observedCatalogue);
            var observedDrives = drives.Copy();
            string? root = Volatile.Read(ref windowsDrive);
            return new StorageEnvironment(observedDrives, linux.Copy(), partial)
            {
                Knowledge = catalogue?.Knowledge,
                ObservationRevision = catalogue?.Revision,
                VerifiedWindowsDrive = observedDrives.Any(drive => drive.Drive == root) ? root : null,
            };
        }, token);
    }

    public Task<InstallationInventory> ReadInstallationsAsync(CancellationToken token)
    {
        var found = new Observations<Match>(StorageSnapshot.MaxRows, Combine);
        StorageInstallationCatalogue? observedCatalogue = null;
        return Capture(budget =>
        {
            if (_catalogue(budget) is not { } catalogue)
            {
                budget.Incomplete();
                return;
            }

            Volatile.Write(ref observedCatalogue, catalogue);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            void Add(StorageInstallationRule rule, string target, params TimelineFact[] evidence)
            {
                budget.Check();
                for (int i = 0; i < evidence.Length; i++)
                    if (evidence[i].Date is { } date && (date.Year < 1990 || date > today))
                        evidence[i] = evidence[i] with { Date = null };
                var variant = catalogue.Knowledge.Variant(rule.Variant)!;
                var match = new Match(variant, target, rule.Method, evidence);
                found.Add(rule.Variant + "|" + target, match, budget);
            }

            foreach (var family in catalogue.RulesFor("windowsPackage").GroupBy(rule => rule.Identity, StringComparer.OrdinalIgnoreCase))
            {
                budget.Check();
                foreach (var package in _reads.RegisteredPackages(family.Key, budget))
                {
                    budget.Check();
                    if (!FamilyMatches(package.FullName, family.Key)) continue;
                    foreach (var rule in family)
                    {
                        if (!TryChild(package.Location, rule.Target, budget, out string target) ||
                            _reads.FileAt(target, budget) is not { } file) continue;
                        Add(rule, target, new("WindowsPackage", null), new("PackageDate", package.PackageDate), new("TargetCreated", file.Created));
                    }
                }
            }

            foreach (var roots in catalogue.RulesFor("nativeTarget").GroupBy(rule => rule.Identity, StringComparer.Ordinal))
            {
                budget.Check();
                string? folder = _reads.KnownFolder(roots.Key);
                foreach (var rule in roots)
                {
                    if (!TryChild(folder, rule.Target, budget, out string target) ||
                        _reads.FileAt(target, budget) is not { } file) continue;
                    if (rule.RequiredTarget is { } companion &&
                        (!TryChild(folder, companion, budget, out string required) || _reads.FileAt(required, budget) is null))
                        continue;
                    Add(rule, target, new TimelineFact("TargetCreated", file.Created));
                }
            }

            var packages = catalogue.RulesFor("globalPackage").Select(rule =>
                (Rule: rule, RelativeRoot: @"node_modules\" + rule.Identity.Replace('/', '\\'))).ToArray();
            if (packages.Length != 0)
            {
                var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int remainingManifestBytes = TotalManifestBytes;
                foreach (var raw in _reads.NpmPrefixes(budget))
                {
                    budget.Check();
                    if (!StorageDiscoveryPath.Full(raw, out string prefix))
                    {
                        budget.Incomplete();
                        continue;
                    }
                    if (!prefixes.Add(prefix)) continue;
                    foreach (var (rule, relativeRoot) in packages)
                    {
                        budget.Check();
                        if (!TryChild(prefix, relativeRoot, budget, out string packageRoot) ||
                            !TryChild(packageRoot, "package.json", budget, out string manifest)) continue;
                        if (remainingManifestBytes == 0)
                        {
                            budget.Incomplete();
                            break;
                        }
                        int ruleBytes = (rule.ManifestKiB ?? StorageInstallationCatalogue.DefaultManifestKiB) * 1024;
                        int fileLimit = Math.Min(remainingManifestBytes, ruleBytes);
                        if (_reads.FileAt(manifest, budget, fileLimit)?.Content is not { } bytes) continue;
                        remainingManifestBytes -= Math.Min(bytes.Length, remainingManifestBytes);
                        if (!StorageInstallationCatalogue.TryManifestTarget(bytes, rule, fileLimit, out string? bin))
                        {
                            budget.Incomplete();
                            continue;
                        }
                        if (bin is null) continue;
                        if (!TryChild(packageRoot, bin, budget, out string target) ||
                            _reads.FileAt(target, budget) is not { } file) continue;
                        Add(rule, target, new(StorageSnapshot.NpmEvidence, null), new("TargetCreated", file.Created));
                    }
                }
            }

            var entryRules = catalogue.RulesFor("windowsEntry").ToLookup(rule => rule.Identity, StringComparer.OrdinalIgnoreCase);
            if (entryRules.Count == 0) return;
            var names = entryRules.Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _reads.UninstallEntries(names, budget))
            {
                budget.Check();
                foreach (var rule in entryRules[entry.Name])
                {
                    if (!rule.Issuers!.Contains(entry.Publisher, StringComparer.OrdinalIgnoreCase) ||
                        !TryChild(entry.Location, rule.Target, budget, out string target) ||
                        _reads.FileAt(target, budget) is not { } file) continue;
                    DateOnly? date = DateOnly.TryParseExact(entry.InstallDate, "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var registered) ? registered : null;
                    Add(rule, target, new("WindowsEntry", null), new("RegistrationDate", date), new("TargetCreated", file.Created));
                }
            }
        }, partial =>
        {
            var catalogue = Volatile.Read(ref observedCatalogue);
            return new InstallationInventory(Rows(found.Copy()), partial)
            {
                Knowledge = catalogue?.Knowledge,
                ObservationRevision = catalogue?.Revision,
            };
        }, token);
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
                if (_isInteractiveAccount is not null && !_isInteractiveAccount()) budget.Incomplete();
                else read(budget);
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

    internal static bool TryChild(string? root, string? relative, StorageDiscoveryBudget budget, out string path)
    {
        if (StorageDiscoveryPath.Child(root, relative, out path)) return true;
        budget.Incomplete();
        return false;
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

    private sealed record Match(StorageVariantIdentity Variant, string Target, string Method, TimelineFact[] Evidence);

    private static Match Combine(Match left, Match right) => left with
    {
        Method = left.Method == "Unknown" ? right.Method : left.Method,
        Evidence = [.. left.Evidence.Concat(right.Evidence).GroupBy(e => e.Kind, StringComparer.Ordinal)
            .SelectMany(group => group.Where(e => e.Date.HasValue).Distinct().Take(2).DefaultIfEmpty(group.First()))]
    };

    private static Installation[] Rows(Match[] matches) =>
        matches.OrderBy(m => m.Variant.Id, StringComparer.Ordinal).ThenBy(m => m.Target, StringComparer.OrdinalIgnoreCase)
            .Select((m, i) =>
            {
                bool npm = m.Method == StorageSnapshot.NpmMethod;
                var evidence = m.Evidence.GroupBy(e => e.Kind, StringComparer.Ordinal).Select(group =>
                {
                    if (!StorageSnapshot.CanHaveDate(group.Key)) return new TimelineFact(group.Key, null);
                    var dates = group.Select(e => e.Date).Where(date => date.HasValue).Distinct().Take(2).ToArray();
                    // A registry view can repeat a clue. Conflicting values give no usable date for that kind.
                    return new TimelineFact(group.Key, dates.Length == 1 ? dates[0] : null);
                }).Where(e => e.Date.HasValue || !StorageSnapshot.CanHaveDate(e.Kind) ||
                    e.Kind == "TargetCreated" && m.Evidence.Length == 1).ToArray();
                return new Installation(FormattableString.Invariant($"i{i + 1:000}"), m.Variant.Id, m.Variant.Product,
                    m.Variant.Label, m.Method, m.Target[..2],
                    npm ? MethodEvidence.Likely : MethodEvidence.Unknown, evidence);
            }).ToArray();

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
    string? WindowsDirectory => null;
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
// PackageDate is the package registry key's last write.
internal sealed record PackagedRegistration(string FullName, string? Location, DateOnly? PackageDate = null);
// Created records when Windows created the current file.
internal sealed record StorageDiscoveryFile(DateOnly? Created, byte[]? Content = null);
