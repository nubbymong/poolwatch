using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PoolWatch.Core.Storage.Preparation;

public enum PreparationPurpose { WindowsTemporary, ToolTemporary, Cache, Repository, DiskImage, Marker }
public enum PreparationBase { UserProfile, LocalAppData, AppData, UserTemp, SystemRoot, SystemDrive, ApprovedCacheOverride }
public enum PreparationTier { AttributeOnly, Direct, Bounded }
public enum PreparationEvidence { Catalogue, CacheOverride }
public enum PreparationCoverage { Planned, Excluded }

public sealed record PreparationRoot(string Id, PreparationPurpose Purpose, PreparationBase Base, string Suffix,
    PreparationTier Tier, int MaxDepth, PreparationEvidence Evidence, PreparationCoverage Coverage,
    string? HarnessId = null, bool SharedStore = false, string? EnvVar = null, string? OverrideSuffix = null);

public sealed record PreparationHarness(string Id, string DisplayName, IReadOnlyList<string> VariantIds,
    IReadOnlyList<string> Markers, IReadOnlyList<string> DataRoots, IReadOnlyList<string> CacheRoots,
    IReadOnlyList<string> WorktreeRoots, IReadOnlyList<string> ProjectMarkers, string Notes, string Confidence,
    string? TemporaryBehaviour, IReadOnlyList<string> DiskFiles);
public sealed record PreparationTempRoot(string Id, string Path, bool Regenerates, bool NeedsAdmin, bool Excluded,
    string? HarnessId);
public sealed record PreparationCache(string Id, string DisplayName, string Kind, string? EnvVar, string DefaultPath,
    bool SharedStore, string? OverrideSuffix);

/// <summary>The validated, immutable Local Preparation policy selected by an installed catalogue.</summary>
public sealed class PreparationSection
{
    public const int MaxBytes = 64 * 1024;
    private const int MaxRecordBytes = 4096;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8
    };

    internal sealed record Harness(string Id, string DisplayName, string[] VariantIds, string[] Markers,
        string[] DataRoots, string[] CacheRoots, string[] WorktreeRoots, string[] ProjectMarkers, string Notes,
        string Confidence, string[] DiskFiles, string? TemporaryBehaviour = null);
    internal sealed record Temp(string Id, string Path, bool Regenerates, bool NeedsAdmin, string? HarnessId = null);
    internal sealed record Cache(string Id, string DisplayName, string Kind, string? EnvVar, string DefaultPath,
        bool SharedStore, string? OverrideSuffix = null);

    public string Revision { get; }
    public string Digest { get; }
    public IReadOnlyList<PreparationHarness> Harnesses { get; }
    public IReadOnlyList<PreparationTempRoot> TempRoots { get; }
    public IReadOnlyList<PreparationCache> Caches { get; }
    public IReadOnlyList<string> ProjectMarkers { get; }
    public IReadOnlyList<string> SkipNames { get; }
    public IReadOnlyList<string> RepositoryRoots { get; }
    public IReadOnlyList<PreparationRoot> Roots { get; }
    private readonly HashSet<string> _variants;

    private PreparationSection(WireDocument data, PreparationCache[] caches, HashSet<string> variants, ReadOnlySpan<byte> utf8)
    {
        Revision = data.Revision;
        Digest = Convert.ToHexStringLower(SHA256.HashData(utf8));
        ProjectMarkers = Array.AsReadOnly(data.ProjectMarkers);
        SkipNames = Array.AsReadOnly(data.SkipNames);
        RepositoryRoots = Array.AsReadOnly(data.RepositoryRoots);
        Harnesses = Array.AsReadOnly(data.Harnesses.Select(h => new PreparationHarness(h.Id, h.DisplayName,
            Array.AsReadOnly(h.VariantIds), Array.AsReadOnly(h.Markers), Array.AsReadOnly(h.DataRoots),
            Array.AsReadOnly(h.CacheRoots), Array.AsReadOnly(h.WorktreeRoots), Array.AsReadOnly(h.ProjectMarkers),
            h.Notes, h.Confidence, h.TemporaryBehaviour, Array.AsReadOnly(h.DiskFiles))).ToArray());
        TempRoots = Array.AsReadOnly(data.TempRoots.Select(t =>
            new PreparationTempRoot(t.Id, t.Path, t.Regenerates, t.NeedsAdmin, Excluded: t.NeedsAdmin, t.HarnessId)).ToArray());
        Caches = Array.AsReadOnly(caches);
        _variants = variants;
        Roots = Array.AsReadOnly(PreparationSectionRules.Roots(this).ToArray());
    }

    /// <summary>Checks that every installation variant observed by a saved preparation run still has a binding.</summary>
    public bool SupportsSavedVariants(IEnumerable<string> savedVariants) => savedVariants.All(_variants.Contains);

    /// <summary>An active catalogue can serve every preparation variant that the previous catalogue admitted.</summary>
    public bool SupportsPreviousVariants(PreparationSection previous) => SupportsSavedVariants(previous._variants);

    /// <summary>Loads the full section or returns null. Installation IDs come from the enclosing validated catalogue.</summary>
    public static PreparationSection? Load(ReadOnlyMemory<byte> utf8, IReadOnlySet<string> installationVariants,
        IEnumerable<string>? savedVariants = null)
    {
        if (utf8.Length is 0 or > MaxBytes) return null;
        try
        {
            using var json = JsonDocument.Parse(utf8, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 8 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (string name in new[] { "harnesses", "tempRoots", "caches" })
            {
                if (!json.RootElement.TryGetProperty(name, out var records) || records.ValueKind != JsonValueKind.Array ||
                    records.EnumerateArray().Any(record => Encoding.UTF8.GetByteCount(record.GetRawText()) > MaxRecordBytes))
                    return null;
            }
            if (json.RootElement.Deserialize<WireDocument>(JsonOptions) is not { Format: 1 } wire ||
                !StorageKnowledge.TryCatalogueVersion(wire.Revision, out _) ||
                wire.Harnesses is not { Length: > 0 and <= 64 } ||
                wire.TempRoots is not { Length: <= 16 } || wire.Caches is not { Length: <= 32 } ||
                !PreparationSectionRules.ValidProjectMarkers(wire.ProjectMarkers, 32, requireGit: true) ||
                !PreparationSectionRules.ValidSkipNames(wire.SkipNames) ||
                !PreparationSectionRules.ValidRepositoryRoots(wire.RepositoryRoots))
                return null;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var variants = new HashSet<string>(StringComparer.Ordinal);
            foreach (var h in wire.Harnesses)
            {
                if (h is null || !PreparationSectionRules.ValidHarness(h) || !ids.Add(h.Id) ||
                    h.VariantIds.Any(id => !installationVariants.Contains(id) || !variants.Add(id)))
                    return null;
            }

            var harnessIds = ids.ToHashSet(StringComparer.Ordinal);
            foreach (var t in wire.TempRoots)
            {
                if (t is null || !PreparationSectionRules.ValidTemp(t) ||
                    !ids.Add(t.Id) || t.HarnessId is { } harnessId && !harnessIds.Contains(harnessId))
                    return null;
            }

            var caches = new PreparationCache[wire.Caches.Length];
            for (int i = 0; i < caches.Length; i++)
            {
                if (wire.Caches[i] is not { } c || !PreparationSectionRules.ValidCache(c) || !ids.Add(c.Id))
                    return null;
                caches[i] = new(c.Id, c.DisplayName, c.Kind, c.EnvVar, c.DefaultPath, c.SharedStore, c.OverrideSuffix);
            }

            if (savedVariants is not null && !savedVariants.All(variants.Contains)) return null;
            return new PreparationSection(wire, caches, variants, utf8.Span);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or DecoderFallbackException)
        {
            return null;
        }
    }

    private sealed record WireDocument(int Format, string Revision, Harness[] Harnesses, Temp[] TempRoots,
        Cache[] Caches, string[] ProjectMarkers, string[] SkipNames, string[] RepositoryRoots);
}
