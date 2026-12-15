using System.Globalization;
using System.Text;

namespace PoolWatch.Core.Storage;

/// <summary>The limits and evidence requirements for a local Storage Watch snapshot.</summary>
public static class StorageSnapshot
{
    internal const string Unknown = "Unknown";
    public const int MaxRows = 32;
    public const string NpmMethod = "npm";
    public const string NpmEvidence = "GlobalPackage";
    private static readonly DateOnly EarliestDate = new(1990, 1, 1);

    internal static bool ValidInputs(StorageBaseline state)
    {
        if (!Enum.IsDefined(state.Step) || !Enum.IsDefined(state.Agent) || state.Usage is not { Count: <= MaxRows } || !ValidTrail(state))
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
        if (inventory.Rows is not { Length: <= MaxRows } || !ValidRevision(inventory.ObservationRevision)) return false;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var latestDate = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var row in inventory.Rows)
        {
            if (row is null || !IsInstallationId(row.Id) || !ids.Add(row.Id) ||
                inventory.Knowledge?.Variant(row.VariantId) is not { } variant ||
                row.Product != variant.Product || row.Variant != variant.Label ||
                (row.Drive != Unknown && !IsDrive(row.Drive)) || row.Evidence is not { Length: <= 6 })
                return false;

            var kinds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var evidence in row.Evidence)
            {
                if (evidence is null || evidence.Kind is null || !variant.Evidence.Contains(evidence.Kind) || !kinds.Add(evidence.Kind) ||
                    (evidence.Date is DateOnly date && (!CanHaveDate(evidence.Kind) || date < EarliestDate || date > latestDate)))
                    return false;
            }

            if ((kinds.Contains("RegistrationDate") && !kinds.Contains("WindowsEntry")) ||
                (kinds.Contains("PackageDate") && !kinds.Contains("WindowsPackage"))) return false;

            if (row.Method == Unknown)
            {
                if (row.Confidence != MethodEvidence.Unknown) return false;
            }
            else if (row.Method != NpmMethod || row.Confidence is not (MethodEvidence.Likely or MethodEvidence.Confirmed) ||
                     !kinds.Contains(NpmEvidence))
                return false;
        }
        return true;
    }

    private static bool ValidEnvironment(StorageEnvironment environment)
    {
        if (environment.Drives is not { Length: <= 26 } || environment.Linux is not { Length: <= MaxRows } ||
            !ValidRevision(environment.ObservationRevision))
            return false;

        var drives = new HashSet<string>(StringComparer.Ordinal);
        return environment.Drives.All(fact => fact is not null && IsDrive(fact.Drive) && drives.Add(fact.Drive) &&
                DisplayText(fact.Label, 100, allowEmpty: true) && DisplayText(fact.FileSystem, 32)) &&
            environment.Linux.All(fact => fact is not null && DisplayText(fact.Name, 100) &&
                (fact.Type == Unknown || environment.Knowledge?.IsWslType(fact.Type) == true) && DisplayText(fact.FileSystem, 32));
    }

    // Only forward edges appear in the saved trail. The two shortcuts merge into the main route.
    private static bool ValidTrail(StorageBaseline state)
    {
        if (state.Trail is not { } trail) return true;
        if (trail.Length > (int)StorageStep.Confirmed) return false;
        var first = trail.Length == 0 ? state.Step : trail[0];
        if (first is not (StorageStep.Welcome or StorageStep.Invitation)) return false;
        for (int index = 0; index < trail.Length; index++)
        {
            var next = index + 1 < trail.Length ? trail[index + 1] : state.Step;
            if (!IsForwardEdge(trail[index], next, state.Inventory?.Rows?.Length ?? -1)) return false;
        }
        return true;
    }

    private static bool IsForwardEdge(StorageStep origin, StorageStep next, int rows) => origin switch
    {
        StorageStep.Welcome => next is StorageStep.Purpose or StorageStep.Invitation,
        StorageStep.Purpose => next is StorageStep.DriveProblem or StorageStep.Invitation,
        StorageStep.DriveProblem => next is StorageStep.DriveActivity or StorageStep.Invitation,
        StorageStep.DriveActivity => next is StorageStep.Causes or StorageStep.Invitation,
        StorageStep.Causes => next is StorageStep.Overview or StorageStep.Invitation,
        StorageStep.Overview => next == StorageStep.Invitation,
        StorageStep.Invitation => next == StorageStep.Environment,
        StorageStep.Environment => next == StorageStep.EnvironmentFacts,
        StorageStep.EnvironmentFacts => next == StorageStep.FindApps,
        StorageStep.FindApps => next == StorageStep.InstalledApps,
        StorageStep.InstalledApps => rows >= 0 && (next is (StorageStep.Review or StorageStep.Confirmed) ||
            (rows > 0 && next is (StorageStep.CurrentUse or StorageStep.AgentCheck))),
        StorageStep.CurrentUse => next is StorageStep.AgentCheck or StorageStep.Review,
        StorageStep.AgentCheck => next == StorageStep.Review,
        StorageStep.Review => next == StorageStep.Confirmed,
        _ => false
    };

    private static bool ValidRevision(string? revision) => revision is null ||
        (revision is { Length: >= 12 and <= 21 } && revision[10] == '.' &&
         DateOnly.TryParseExact(revision.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture,
             DateTimeStyles.None, out _) && revision[11] is >= '1' and <= '9' &&
         int.TryParse(revision.AsSpan(11), NumberStyles.None, CultureInfo.InvariantCulture, out _));

    private static bool IsDrive(string drive) => drive is { Length: 2 } && drive[0] is >= 'A' and <= 'Z' && drive[1] == ':';

    private static bool IsInstallationId(string id) =>
        id is { Length: 4 } && id[0] == 'i' && id != "i000" &&
        char.IsAsciiDigit(id[1]) && char.IsAsciiDigit(id[2]) && char.IsAsciiDigit(id[3]);

    public static bool CanHaveDate(string kind) => kind is "RegistrationDate" or "PackageDate" or "TargetCreated";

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
