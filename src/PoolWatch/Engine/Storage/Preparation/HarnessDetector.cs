using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

/// <summary>Compares catalogue marker metadata with current native targets and matching cached install evidence.</summary>
internal sealed class HarnessDetector(IPreparationMetadataSource metadata)
{
    public HarnessFact[] Detect(StorageInstallationCatalogue catalogue, Func<PreparationBase, string?> resolveApprovedBase,
        IReadOnlySet<string> matchingVerifiedVariants, Budget budget, CancellationToken token = default)
    {
        if (catalogue.Preparation is not { } preparation) return [];
        var harnessRoots = preparation.Roots.Where(root => root.HarnessId is not null &&
            root.Coverage == PreparationCoverage.Planned).ToLookup(root => root.HarnessId, StringComparer.Ordinal);
        var nativeRules = catalogue.RulesFor("nativeTarget").ToLookup(rule => rule.Variant, StringComparer.Ordinal);
        var active = catalogue.Rules.Where(rule => !rule.Retired).Select(rule => rule.Variant).ToHashSet(StringComparer.Ordinal);
        var facts = new HarnessFact[preparation.Harnesses.Count];
        for (int i = 0; i < facts.Length; i++)
        {
            var harness = preparation.Harnesses[i];
            bool present = false, absent = false, gap = false;
            foreach (var marker in harnessRoots[harness.Id].Where(root => root.Purpose == PreparationPurpose.Marker))
            {
                if (!CanRead())
                {
                    gap = true;
                    break;
                }

                var markerType = marker.Suffix == ".claude.json" ? PreparationEntryKind.File : PreparationEntryKind.Directory;
                var result = Probe(marker.Base, marker.Suffix, markerType, out bool found);
                present |= found;
                bool unreadable = Unreadable(result);
                absent |= !found && !unreadable;
                gap |= unreadable;
            }

            bool verified = false;
            foreach (string variant in harness.VariantIds)
            {
                if (!CanRead())
                {
                    gap = true;
                    break;
                }
                if (nativeRules.Contains(variant))
                {
                    foreach (var rule in nativeRules[variant])
                    {
                        if (!CanRead())
                        {
                            gap = true;
                            break;
                        }
                        if (ApprovedNativeTarget(rule) is not { } target) continue;
                        var install = Probe(target.Base, target.Suffix, PreparationEntryKind.File, out verified);
                        if (verified) break;
                        gap |= Unreadable(install);
                    }
                }
                else if (present && active.Contains(variant) && matchingVerifiedVariants.Contains(variant))
                {
                    verified = true;
                }
                if (verified) break;
            }

            HarnessEvidence evidence = verified ? HarnessEvidence.Verified
                : present ? HarnessEvidence.Trace
                : absent && !gap ? HarnessEvidence.Absent
                : HarnessEvidence.Unknown;
            bool readableLocation = false;
            if (verified)
            {
                foreach (var location in harnessRoots[harness.Id].Where(root => root.Purpose is
                    PreparationPurpose.ToolTemporary or PreparationPurpose.Cache or PreparationPurpose.DiskImage))
                {
                    if (!CanRead())
                    {
                        gap = true;
                        break;
                    }

                    var kind = location.Purpose == PreparationPurpose.DiskImage ? PreparationEntryKind.File : PreparationEntryKind.Directory;
                    var read = Probe(location.Base, location.Suffix, kind, out bool found);
                    readableLocation |= found;
                    bool unreadable = Unreadable(read);
                    absent |= !found && !unreadable;
                    gap |= unreadable;
                }
            }

            facts[i] = new(harness.Id, evidence, verified && absent, !readableLocation) { EvidenceGap = gap };
        }
        return facts;

        bool CanRead() => !token.IsCancellationRequested && budget.TryTake(0);

        DirectoryReadResult Probe(PreparationBase baseId, string suffix, PreparationEntryKind kind, out bool found)
        {
            found = false;
            if (resolveApprovedBase(baseId) is not { } root)
                return new(DirectoryReadState.Skipped, ReasonCode.InvalidParameter);
            string path = root.EndsWith('\\') ? root + suffix : root + "\\" + suffix;
            if (suffix.Contains('*'))
            {
                bool matched = false;
                var read = metadata.ReadPattern(root, path, kind, (_, _) => matched = true, budget.TryTake, token);
                found = matched && read.State != DirectoryReadState.Stopped;
                return read;
            }

            var observation = metadata.ReadExact(root, path, kind, budget.TryTake, token);
            found = observation.Read.State == DirectoryReadState.Complete && observation.Entry is not null;
            return observation.Read;
        }
    }

    private static bool Unreadable(DirectoryReadResult result) =>
        result.State != DirectoryReadState.Complete && !Enumerator.MissingPath(result);

    private static (PreparationBase Base, string Suffix)? ApprovedNativeTarget(StorageInstallationRule rule) =>
        (rule.Variant, rule.Identity, rule.Target, rule.RequiredTarget) switch
        {
            ("v04", "localAppData", @"Programs\OpenAI\Codex\bin\codex.exe", null) => (PreparationBase.LocalAppData, rule.Target),
            ("v06", "userProfile", @".local\bin\claude.exe", null) => (PreparationBase.UserProfile, rule.Target),
            ("v07", "localAppData", @"GitHubCopilotCLI\copilot.exe", null) => (PreparationBase.LocalAppData, rule.Target),
            ("v13", "localAppData", @"Programs\GitHub Copilot\github.exe", null) => (PreparationBase.LocalAppData, rule.Target),
            ("v20", "localAppData", @"Programs\cursor\Cursor.exe", null) => (PreparationBase.LocalAppData, rule.Target),
            _ => null
        };
}
