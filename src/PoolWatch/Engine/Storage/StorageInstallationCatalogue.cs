using System.Text;
using System.Text.Json;
using PoolWatch.Core.Storage;

namespace PoolWatch.Engine.Storage;

/// <summary>The installed, versioned rule data contains identities, exact checks and references.</summary>
internal sealed record StorageInstallationCatalogue(int Format, string Revision, StorageInstallationVariant[] Variants, StorageInstallationRule[] Rules)
{
    internal const string RelativePath = @"knowledge\storage\installation-catalogue.json";
    internal const int MaxBytes = 32 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 8
    };

    public static StorageInstallationCatalogue? LoadDeployed(StorageDiscoveryBudget budget)
    {
        if (!StorageDiscoveryPath.Child(AppContext.BaseDirectory, RelativePath, out string path)) return null;
        return StorageDiscoveryDisk.FileAt(path, budget, MaxBytes)?.Content is { } bytes ? Parse(bytes) : null;
    }

    internal static StorageInstallationCatalogue? Parse(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) return null;
        try
        {
            if (JsonSerializer.Deserialize<StorageInstallationCatalogue>(bytes, JsonOptions) is not { Format: 1 } data ||
                !Plain(data.Revision, 24) || data.Variants is not { Length: > 0 and <= 7 } ||
                data.Rules is not { Length: > 0 and <= 24 }) return null;
            var variants = new HashSet<string>(StringComparer.Ordinal);
            foreach (var variant in data.Variants)
                if (variant is null || !StorageSnapshot.MatchesVariant(variant.Id, variant.Product, variant.Label) ||
                    !variants.Add(variant.Id) || !Plain(variant.Brand, 32)) return null;

            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in data.Rules)
            {
                if (rule is null || !variants.Contains(rule.Variant) || !Plain(rule.Identity, 96) ||
                    rule.Sources is not { Length: > 0 and <= 6 } || !rule.Sources.All(Reference) || !ValidRule(rule) ||
                    !identities.Add($"{rule.Kind}|{rule.Identity}|{rule.Target}")) return null;
            }
            return data;
        }
        catch (Exception ex) when (BadJson(ex)) { return null; }
    }

    private static bool ValidRule(StorageInstallationRule rule)
    {
        bool executable = rule.Target is { } target && StorageDiscoveryPath.Relative(target) &&
            target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (rule.Method != (rule.Kind == "globalPackage" ? "npm" : "Unknown")) return false;
        return rule.Kind switch
        {
            "windowsPackage" => executable && rule.Variant is "v01" or "v05" &&
                ValidFamily(rule.Identity) && rule.Command is null && rule.Issuers is null,
            "windowsEntry" => executable && !rule.Target!.Contains('\\') && rule.Command is null &&
                rule.Issuers is { Length: > 0 and <= 3 } && rule.Issuers.All(s => Plain(s, 64)),
            "nativeTarget" => executable && rule.Variant is "v04" or "v06" &&
                rule.Identity is "userProfile" or "localAppData" && rule.Command is null && rule.Issuers is null,
            "globalPackage" => rule.Variant is "v04" or "v06" or "v07" or "v09" &&
                ValidNpmName(rule.Identity) && rule.Command is { } command && NpmWord(command) &&
                rule.Target is null && rule.Issuers is null,
            _ => false
        };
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
    string? Target = null, string? Command = null, string[]? Issuers = null);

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
