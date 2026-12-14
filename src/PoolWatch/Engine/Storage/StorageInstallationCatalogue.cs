using System.Globalization;
using System.Text;
using System.Text.Json;
using PoolWatch.Core.Storage;

namespace PoolWatch.Engine.Storage;

/// <summary>The validated data for the exact Windows readers and the bounded review prompt.</summary>
internal sealed class StorageInstallationCatalogue
{
    internal const string RelativePath = @"knowledge\storage\installation-catalogue.json";
    internal const int MaxBytes = 128 * 1024;
    internal const int DefaultManifestKiB = 64;
    private const int MaxManifestKiB = 256;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 8
    };

    private sealed record Document(int Format, string Revision, StorageInstallationVariant[] Variants, StorageInstallationRule[] Rules,
        StorageWslVersion[] WslVersions, StorageEvidenceGuide[] Evidence, StorageAgentRecommendation[] AgentRecommendations);

    private readonly ILookup<string, StorageInstallationRule> _rulesByKind;
    private readonly Dictionary<string, string> _ruleBindings;
    private readonly Dictionary<string, string> _variantBrands;
    public string Revision { get; }
    public (int DateNumber, int Sequence) Version { get; }
    public IReadOnlyList<StorageInstallationVariant> Variants { get; }
    public IReadOnlyList<StorageInstallationRule> Rules { get; }
    public StorageKnowledge Knowledge { get; }

    private StorageInstallationCatalogue(Document document, (int DateNumber, int Sequence) version)
    {
        Revision = document.Revision;
        Version = version;
        Variants = Array.AsReadOnly(document.Variants);
        Rules = Array.AsReadOnly(document.Rules);
        _ruleBindings = Rules.ToDictionary(RuleKey, rule => rule.Variant, StringComparer.OrdinalIgnoreCase);
        _variantBrands = Variants.ToDictionary(variant => variant.Id, variant => variant.Brand, StringComparer.Ordinal);
        _rulesByKind = document.Rules.Where(rule => !rule.Retired).ToLookup(rule => rule.Kind, StringComparer.Ordinal);
        var byVariant = document.Rules.ToLookup(rule => rule.Variant, StringComparer.Ordinal);
        Knowledge = new StorageKnowledge(Variants.Select(v => new StorageVariantIdentity(v.Id, v.Product, v.Label,
            byVariant[v.Id].SelectMany(rule => ReaderEvidence(rule.Kind)).ToHashSet(StringComparer.Ordinal))),
            document.Evidence, document.WslVersions, document.AgentRecommendations);
    }

    public IEnumerable<StorageInstallationRule> RulesFor(string kind) => _rulesByKind[kind];

    public bool IsCompatibleSuccessor(StorageInstallationCatalogue candidate) =>
        candidate.Version.CompareTo(Version) > 0 &&
        candidate.Knowledge.SupportsPreviousObservations(Knowledge) &&
        _variantBrands.All(v => candidate._variantBrands.GetValueOrDefault(v.Key) == v.Value) &&
        _ruleBindings.All(rule => candidate._ruleBindings.GetValueOrDefault(rule.Key) == rule.Value);

    public static StorageInstallationCatalogue? LoadDeployed(StorageDiscoveryBudget budget)
    {
        if (!StorageDiscoveryPath.Child(AppContext.BaseDirectory, RelativePath, out string path)) return null;
        return StorageDiscoveryDisk.FileAt(path, budget, MaxBytes, noWait: true)?.Content is { } bytes ? Parse(bytes) : null;
    }

    internal static StorageInstallationCatalogue? Parse(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) return null;
        try
        {
            if (JsonSerializer.Deserialize<Document>(bytes, JsonOptions) is not { Format: 1 } data ||
                !TryVersion(data.Revision, out var version) || data.Variants is not { Length: > 0 and <= 256 } ||
                data.Rules is not { Length: > 0 and <= 512 } ||
                !ValidWsl(data.WslVersions) || !ValidEvidence(data.Evidence) || !ValidRecommendations(data.AgentRecommendations))
                return null;

            var variants = new HashSet<string>(StringComparer.Ordinal);
            var labels = new HashSet<(string Product, string Label)>();
            foreach (var variant in data.Variants)
                if (variant is null || !ValidId(variant.Id) || !variants.Add(variant.Id) ||
                    !Label(variant.Brand, 32) || !Label(variant.Product, 48) || !Label(variant.Label, 40) ||
                    !labels.Add((variant.Product.ToUpperInvariant(), variant.Label.ToUpperInvariant()))) return null;

            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var covered = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rule in data.Rules)
            {
                if (rule is null || !variants.Contains(rule.Variant) || !Plain(rule.Identity, 96) ||
                    rule.Sources is not { Length: > 0 and <= 6 } || !rule.Sources.All(Reference) || !ValidRule(rule) ||
                    !identities.Add(RuleKey(rule))) return null;
                covered.Add(rule.Variant);
            }
            if (!covered.SetEquals(variants) || !data.AgentRecommendations.All(r => variants.Contains(r.Variant)) ||
                data.Rules.Where(rule => !rule.Retired).GroupBy(rule => rule.Kind).Any(group => group.Count() > (group.Key == "globalPackage" ? 24 : 16)))
                return null;
            return new StorageInstallationCatalogue(data, version);
        }
        catch (Exception ex) when (BadJson(ex)) { return null; }
    }

    private static string RuleKey(StorageInstallationRule rule) => $"{rule.Kind}|{rule.Identity}|{rule.Target}";

    private static bool TryVersion(string? revision, out (int DateNumber, int Sequence) version)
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

    private static bool ValidId(string? id) => id is { Length: 3 or 4 } && id[0] == 'v' && id != "v00" &&
        char.IsAsciiDigit(id[1]) && char.IsAsciiDigit(id[2]) &&
        (id.Length == 3 || (id[1] != '0' && char.IsAsciiDigit(id[3])));

    private static bool Label(string? text, int limit) => text is { Length: > 0 } && text.Length <= limit &&
        char.IsAsciiLetterOrDigit(text[0]) && text[^1] != ' ' &&
        text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '.' or '+' or '_' or '(' or ')' or '-');

    private static bool ValidWsl(StorageWslVersion[]? items)
    {
        if (items is not { Length: > 0 and <= 8 }) return false;
        var versions = new HashSet<int>();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Unknown" };
        return items.All(item => item is { Version: > 0 and <= 32 } && versions.Add(item.Version) &&
            Label(item.Label, 32) && labels.Add(item.Label));
    }

    private static bool ValidRecommendations(StorageAgentRecommendation[]? recommendations) =>
        recommendations is { Length: 2 } && recommendations.All(r => r is not null &&
            (r.Variant == StorageKnowledge.AgentVariant(AgentChoice.Codex) ||
             r.Variant == StorageKnowledge.AgentVariant(AgentChoice.ClaudeCode)) &&
            Label(r.Model, 48) && Label(r.Effort, 32)) && recommendations[0].Variant != recommendations[1].Variant;

    private static bool ValidEvidence(StorageEvidenceGuide[]? evidence)
    {
        if (evidence is not { Length: 6 }) return false;
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in evidence)
        {
            if (item is null || !kinds.Add(item.Kind) || item.Events is not { Count: > 0 and <= 4 } ||
                item.Events.Distinct(StringComparer.Ordinal).Count() != item.Events.Count) return false;
            if (!(item.Kind switch
            {
                "WindowsEntry" or "RegistrationDate" => item.Source == "uninstallEntry" &&
                    item.Events.All(e => e is "registration" or "servicing"),
                "WindowsPackage" or "PackageDate" => item.Source == "packageRegistration" &&
                    item.Events.All(e => e is "registration" or "servicing"),
                StorageSnapshot.NpmEvidence => item.Source == "globalPackageManifest" && item.Events.All(e => e == "packageRecord"),
                "TargetCreated" => item.Source == "fileMetadata" && item.Events.All(e => e is "creation" or "copy" or "update"),
                _ => false
            })) return false;
        }
        return true;
    }

    private static string[] ReaderEvidence(string kind) => kind switch
    {
        "windowsPackage" => ["WindowsPackage", "PackageDate", "TargetCreated"],
        "windowsEntry" => ["WindowsEntry", "RegistrationDate", "TargetCreated"],
        "nativeTarget" => ["TargetCreated"],
        "globalPackage" => [StorageSnapshot.NpmEvidence, "TargetCreated"],
        _ => []
    };

    private static bool ValidRule(StorageInstallationRule rule)
    {
        bool executable = rule.Target is { } target && StorageDiscoveryPath.Relative(target) &&
            target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (rule.Method != (rule.Kind == "globalPackage" ? StorageSnapshot.NpmMethod : "Unknown") ||
            (rule.ManifestKiB is int limit && (rule.Kind != "globalPackage" || limit is < 1 or > MaxManifestKiB)) ||
            (rule.RequiredTarget is not null && rule.Kind != "nativeTarget")) return false;
        return rule.Kind switch
        {
            "windowsPackage" => executable && ValidFamily(rule.Identity) && rule.Command is null && rule.Issuers is null,
            "windowsEntry" => executable && rule.Command is null &&
                rule.Issuers is { Length: > 0 and <= 3 } && rule.Issuers.All(s => Plain(s, 64)) &&
                rule.Issuers.Distinct(StringComparer.OrdinalIgnoreCase).Count() == rule.Issuers.Length,
            "nativeTarget" => (executable && rule.RequiredTarget is null || ValidScriptPair(rule.Target, rule.RequiredTarget)) &&
                rule.Identity is "userProfile" or "localAppData" && rule.Command is null && rule.Issuers is null,
            "globalPackage" => ValidNpmName(rule.Identity) && rule.Command is { } command && NpmWord(command) &&
                rule.Target is null && rule.Issuers is null,
            _ => false
        };
    }

    private static bool ValidScriptPair(string? target, string? companion)
    {
        if (target is null || !target.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            companion is null || !companion.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
            !StorageDiscoveryPath.Relative(target) || !StorageDiscoveryPath.Relative(companion)) return false;

        int separator = target.IndexOf('\\');
        return separator > 0 && companion.Length > separator && companion[separator] == '\\' &&
            target.AsSpan(0, separator).Equals(companion.AsSpan(0, separator), StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidFamily(string value)
    {
        string[] parts = value.Split('_');
        return parts.Length == 2 && parts[0].Length >= 3 && parts[0].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') &&
            parts[1].Length == 13 && parts[1].All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));
    }

    private static bool ValidNpmName(string value)
    {
        string[] parts = value.Split('/');
        return parts.Length == 1 ? NpmWord(parts[0])
            : parts.Length == 2 && parts[0].StartsWith('@') && NpmWord(parts[0][1..]) && NpmWord(parts[1]);
    }

    private static bool NpmWord(string text) => text.Length is > 0 and <= 48 && char.IsAsciiLetterOrDigit(text[0]) &&
        text.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_' or '.');

    private static bool Plain(string? text, int limit) => text is not null && WindowsStorageDiscovery.Text(text, limit) == text;

    private static bool Reference(string? url) => url is { Length: > 0 and <= 512 } &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0;

    internal static bool TryManifestTarget(byte[] bytes, StorageInstallationRule rule, int maxBytes, out string? target)
    {
        target = null;
        if (bytes.Length == 0 || bytes.Length > maxBytes) return false;
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            var json = document.RootElement;
            if (json.ValueKind != JsonValueKind.Object ||
                !json.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) return false;
            if (name.GetString() != rule.Identity) return true;
            if (!json.TryGetProperty("bin", out var bin)) return false;
            string? relative = bin.ValueKind switch
            {
                JsonValueKind.Object when bin.TryGetProperty(rule.Command!, out var command) && command.ValueKind == JsonValueKind.String =>
                    command.GetString(),
                JsonValueKind.String when rule.Identity.Split('/')[^1] == rule.Command => bin.GetString(),
                _ => null
            };
            if (relative is null) return false;
            // npm bin paths are relative to this exact package. Only the declared command's own target is checked.
            if (relative.StartsWith("./", StringComparison.Ordinal)) relative = relative[2..];
            relative = relative.Replace('/', '\\');
            if (!StorageDiscoveryPath.Relative(relative)) return false;
            string extension = Path.GetExtension(relative).ToLowerInvariant();
            if (extension is not (".exe" or ".js" or ".mjs" or ".cjs") &&
                !(extension.Length == 0 && Path.GetFileName(relative).Equals(rule.Command, StringComparison.Ordinal))) return false;
            target = relative;
            return true;
        }
        catch (Exception ex) when (BadJson(ex)) { return false; }
    }

    private static bool BadJson(Exception error) => error is JsonException or InvalidOperationException or DecoderFallbackException;
}

internal sealed record StorageInstallationVariant(string Id, string Brand, string Product, string Label);
internal sealed record StorageInstallationRule(string Kind, string Variant, string Identity, string Method, string[] Sources,
    string? Target = null, string? Command = null, string[]? Issuers = null, bool Retired = false, int? ManifestKiB = null,
    string? RequiredTarget = null);

internal static class StorageDiscoveryPath
{
    private const int MaxPath = 512;
    private static readonly char[] Invalid = ['/', ':', '?', '*', '"', '<', '>', '|', '%'];

    public static bool Full(string? text, out string path)
    {
        path = "";
        if (text is not { Length: >= 3 and <= MaxPath } || !char.IsAsciiLetter(text[0]) || text[1] != ':' || text[2] != '\\')
            return false;
        string tail = text[3..].TrimEnd('\\');
        if (tail.Length > 0 && !Relative(tail)) return false;
        path = char.ToUpperInvariant(text[0]) + @":\" + tail;
        return true;
    }

    public static bool Child(string? folder, string? relative, out string path)
    {
        path = "";
        if (!Full(folder, out string root) || !Relative(relative)) return false;
        return Full(root.TrimEnd('\\') + "\\" + relative, out path);
    }

    public static bool Relative(string? relative)
    {
        if (relative is not { Length: > 0 and <= MaxPath } || relative.IndexOfAny(Invalid) >= 0) return false;
        string[] parts = relative.Split('\\');
        return parts.Length <= 16 && parts.All(Component);
    }

    private static bool Component(string name)
    {
        if (name.Length == 0 || WindowsStorageDiscovery.Text(name, 255) != name || name.EndsWith('.') || name is "." or "..")
            return false;
        string deviceName = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return deviceName is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$") &&
            !(deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.Ordinal) ||
                deviceName.StartsWith("LPT", StringComparison.Ordinal)) &&
                (char.IsAsciiDigit(deviceName[3]) || deviceName[3] is '¹' or '²' or '³'));
    }
}
