using System.Globalization;
using System.Text;

namespace PoolWatch.Core.Storage;

/// <summary>The catalogue and the limits for a local Storage Watch snapshot.</summary>
public static class StorageSnapshot
{
    internal const string Unknown = "Unknown";
    private const int MaxRows = 32;
    private static readonly DateOnly EarliestDate = new(1990, 1, 1);

    internal readonly record struct Variant(string Product, string Label, string Method, string MethodBasis)
    {
        internal bool Matches(string product, string label) => product == Product && label == Label;
    }

    /// <summary>Checks the canonical display names used in a Storage Watch snapshot and review prompt.</summary>
    public static bool MatchesVariant(string variantId, string product, string label) =>
        Catalogue(variantId) is { } variant && variant.Matches(product, label);

    internal static Variant? Catalogue(string variantId) => variantId switch
    {
        "v01" => new Variant("ChatGPT", "Desktop app", "Microsoft Store", "WindowsPackage"),
        "v04" => new Variant("Codex", "Command line", "npm", "GlobalPackage"),
        "v05" => new Variant("Claude", "Desktop app", Unknown, "WindowsPackage"),
        "v06" => new Variant("Claude Code", "Command line", "npm", "GlobalPackage"),
        "v07" => new Variant("GitHub Copilot", "Command line", "npm", "GlobalPackage"),
        "v09" => new Variant("OpenCode", "Command line", "npm", "GlobalPackage"),
        "v12" => new Variant("Antigravity", "IDE", "Vendor installer", "WindowsEntry"),
        _ => null
    };

    internal static bool ValidInputs(StorageBaseline state)
    {
        if (!Enum.IsDefined(state.Step) || !Enum.IsDefined(state.Agent) || state.Usage is not { Count: <= 7 })
            return false;

        if (state.Environment is { } environment)
        {
            if (!ValidEnvironment(environment)) return false;
        }
        else if ((int)state.Step >= (int)StorageStep.EnvironmentFacts || state.Inventory is not null)
            return false;

        if (state.Inventory is not { } inventory)
            return (int)state.Step < (int)StorageStep.InstalledApps && state.Usage.Count == 0 && state.Agent == AgentChoice.None;

        if (!ValidInventory(inventory)) return false;
        return state.Usage.All(answer => Enum.IsDefined(answer.Value) && inventory.Rows.Any(row => row.VariantId == answer.Key));
    }

    internal static bool ValidInventory(InstallationInventory inventory)
    {
        if (inventory.Rows is not { Length: <= MaxRows }) return false;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var latestDate = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var row in inventory.Rows)
        {
            if (row is null || !IsInstallationId(row.Id) || !ids.Add(row.Id) ||
                Catalogue(row.VariantId) is not { } variant || !variant.Matches(row.Product, row.Variant) ||
                (row.Drive != Unknown && !IsDrive(row.Drive)) || row.Evidence is not { Length: <= 6 })
                return false;

            var kinds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var evidence in row.Evidence)
            {
                if (evidence is null || !IsEvidenceKind(evidence.Kind) || !kinds.Add(evidence.Kind) ||
                    (evidence.Date is DateOnly date && (date < EarliestDate || date > latestDate)))
                    return false;
            }

            if (row.Method == Unknown)
            {
                if (row.Confidence != MethodEvidence.Unknown) return false;
            }
            else if (row.Method != variant.Method || row.Confidence is not (MethodEvidence.Likely or MethodEvidence.Confirmed) ||
                     !kinds.Contains(variant.MethodBasis))
                return false;
        }
        return true;
    }

    private static bool ValidEnvironment(StorageEnvironment environment)
    {
        if (environment.Drives is not { Length: <= 26 } || environment.Linux is not { Length: <= MaxRows })
            return false;

        var drives = new HashSet<string>(StringComparer.Ordinal);
        return environment.Drives.All(fact => fact is not null && IsDrive(fact.Drive) && drives.Add(fact.Drive) &&
                DisplayText(fact.Label, 100, allowEmpty: true) && DisplayText(fact.FileSystem, 32)) &&
            environment.Linux.All(fact => fact is not null && DisplayText(fact.Name, 100) &&
                DisplayText(fact.Type, 32) && DisplayText(fact.FileSystem, 32));
    }

    private static bool IsDrive(string drive) => drive is { Length: 2 } && drive[0] is >= 'A' and <= 'Z' && drive[1] == ':';

    private static bool IsInstallationId(string id) =>
        id is { Length: 4 } && id[0] == 'i' && id != "i000" &&
        char.IsAsciiDigit(id[1]) && char.IsAsciiDigit(id[2]) && char.IsAsciiDigit(id[3]);

    private static bool IsEvidenceKind(string kind) =>
        kind is "WindowsEntry" or "WindowsPackage" or "GlobalPackage" or "RegistrationDate" or "PackageDate" or "TargetCreated";

    private static bool DisplayText(string value, int limit, bool allowEmpty = false)
    {
        if (value is null || value.Length > limit || (!allowEmpty && string.IsNullOrWhiteSpace(value)))
            return false;

        foreach (var rune in value.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune == Rune.ReplacementChar || category is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
        }
        return true;
    }
}
