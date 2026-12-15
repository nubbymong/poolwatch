using System.Collections.Frozen;
using System.Globalization;

namespace PoolWatch.Core.Storage;

public sealed record StorageVariantIdentity(string Id, string Product, string Label, IReadOnlySet<string> Evidence);
public sealed record StorageEvidenceGuide(string Kind, string Source, IReadOnlyList<string> Events);
public sealed record StorageWslVersion(int Version, string Label);
public sealed record StorageAgentRecommendation(string Variant, string Model, string Effort);

/// <summary>Read-only information obtained from a trusted installation catalogue, separate from saved observations.</summary>
public sealed class StorageKnowledge
{
    private readonly FrozenDictionary<string, StorageVariantIdentity> _variants;
    private readonly FrozenDictionary<string, StorageEvidenceGuide> _evidence;
    private readonly FrozenDictionary<int, string> _wsl;
    private readonly FrozenSet<string> _wslLabels;
    private readonly FrozenDictionary<string, StorageAgentRecommendation> _recommendations;

    public StorageKnowledge(IEnumerable<StorageVariantIdentity> variants, IEnumerable<StorageEvidenceGuide> evidence,
        IEnumerable<StorageWslVersion> wsl, IEnumerable<StorageAgentRecommendation> recommendations)
    {
        _variants = variants.ToFrozenDictionary(v => v.Id, v => v with
        {
            Evidence = v.Evidence.ToFrozenSet(StringComparer.Ordinal)
        }, StringComparer.Ordinal);
        _evidence = evidence.ToFrozenDictionary(e => e.Kind, e => e with
        {
            Events = Array.AsReadOnly(e.Events.ToArray())
        }, StringComparer.Ordinal);
        _wsl = wsl.ToFrozenDictionary(v => v.Version, v => v.Label);
        _wslLabels = _wsl.Values.ToFrozenSet(StringComparer.Ordinal);
        _recommendations = recommendations.ToFrozenDictionary(r => r.Variant, StringComparer.Ordinal);
    }

    public StorageVariantIdentity? Variant(string? id) => id is null ? null : _variants.GetValueOrDefault(id);

    public string WslType(int? version) =>
        version is int number ? _wsl.GetValueOrDefault(number, StorageSnapshot.Unknown) : StorageSnapshot.Unknown;

    public StorageAgentRecommendation? Recommendation(AgentChoice agent) =>
        AgentVariant(agent) is { } variant ? _recommendations.GetValueOrDefault(variant) : null;

    public static string? AgentVariant(AgentChoice agent) => agent switch
    {
        AgentChoice.Codex => "v04",
        AgentChoice.ClaudeCode => "v06",
        _ => null
    };

    internal bool IsWslType(string? label) => label is not null && _wslLabels.Contains(label);
    internal StorageEvidenceGuide? Evidence(string kind) => _evidence.GetValueOrDefault(kind);

    public static bool IsDisplayLabel(string? text, int limit) => text is { Length: > 0 } && text.Length <= limit &&
        char.IsAsciiLetterOrDigit(text[0]) && text[^1] != ' ' &&
        text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '.' or '+' or '_' or '(' or ')' or '-');

    public static bool IsAllowedEvidenceGuide(StorageEvidenceGuide? guide)
    {
        if (guide is not { Events: { Count: > 0 and <= 4 } events } ||
            events.Distinct(StringComparer.Ordinal).Count() != events.Count) return false;

        return guide.Kind switch
        {
            "WindowsEntry" or "RegistrationDate" => guide.Source == "uninstallEntry" &&
                events.All(e => e is "registration" or "servicing"),
            "WindowsPackage" or "PackageDate" => guide.Source == "packageRegistration" &&
                events.All(e => e is "registration" or "servicing"),
            StorageSnapshot.NpmEvidence => guide.Source == "globalPackageManifest" && events.All(e => e == "packageRecord"),
            "TargetCreated" => guide.Source == "fileMetadata" && events.All(e => e is "creation" or "copy" or "update"),
            _ => false
        };
    }

    public static bool TryCatalogueVersion(string? revision, out (int DateNumber, int Sequence) version)
    {
        version = default;
        if (revision is not { Length: >= 12 and <= 21 } || revision[10] != '.' || revision[11] == '0' ||
            !DateOnly.TryParseExact(revision.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;

        var sequence = revision.AsSpan(11);
        foreach (char digit in sequence)
            if (!char.IsAsciiDigit(digit)) return false;
        if (!int.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return false;
        version = (date.DayNumber, number);
        return true;
    }

    public bool SupportsPreviousObservations(StorageKnowledge previous) =>
        previous._variants.Values.All(v => Variant(v.Id) is { } current &&
            current.Product == v.Product && current.Label == v.Label && v.Evidence.IsSubsetOf(current.Evidence)) &&
        previous._wsl.All(v => _wsl.TryGetValue(v.Key, out string? label) && label == v.Value);
}
