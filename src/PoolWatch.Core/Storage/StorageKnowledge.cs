using System.Collections.Frozen;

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
    internal StorageEvidenceGuide Evidence(string kind) => _evidence[kind];

    public bool SupportsPreviousObservations(StorageKnowledge previous) =>
        previous._variants.Values.All(v => Variant(v.Id) is { } current &&
            current.Product == v.Product && current.Label == v.Label && v.Evidence.IsSubsetOf(current.Evidence)) &&
        previous._evidence.Values.All(e => _evidence.TryGetValue(e.Kind, out var current) &&
            current.Source == e.Source && current.Events.SequenceEqual(e.Events, StringComparer.Ordinal)) &&
        previous._wsl.All(v => _wsl.TryGetValue(v.Key, out string? label) && label == v.Value);
}
