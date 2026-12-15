using System.Security.Cryptography;
using System.Text;

namespace PoolWatch.Core.Storage.Preparation;

internal static partial class PreparationSectionRules
{
    private sealed record HarnessRule(string[] Variants, string[] Markers, string[] DataRoots, string[] CacheRoots,
        string[] Worktrees, string[] DiskFiles);
    private sealed record TempRule(string Path, bool Regenerates, bool NeedsAdmin, string? HarnessId);
    private sealed record CacheRule(string Kind, string? EnvVar, string Path, bool SharedStore, string? OverrideSuffix, bool AllowDescendants = false);

    public static bool ValidHarness(PreparationSection.Harness h) =>
        h.Id is not null && HarnessPolicy.TryGetValue(h.Id, out var rule) && StorageKnowledge.IsDisplayLabel(h.DisplayName, 60) &&
        Allowed(h.VariantIds, rule.Variants, 8) && h.VariantIds.Length == rule.Variants.Length &&
        Allowed(h.Markers, rule.Markers, 6) && h.Markers.Length > 0 &&
        Allowed(h.DataRoots, rule.DataRoots, 8) && Allowed(h.CacheRoots, rule.CacheRoots, 8) &&
        Allowed(h.WorktreeRoots, rule.Worktrees, 4) && Allowed(h.DiskFiles, rule.DiskFiles, 4) &&
        ValidProjectMarkers(h.ProjectMarkers, 8) && Plain(h.Notes, 200) &&
        (h.TemporaryBehaviour is null || (h.Id == "codex" && Plain(h.TemporaryBehaviour, 200))) &&
        h.Confidence is "confirmed" or "verify";

    public static bool ValidTemp(PreparationSection.Temp t) =>
        t.Id is not null && TempPolicy.TryGetValue(t.Id, out var rule) &&
        rule == new TempRule(t.Path, t.Regenerates, t.NeedsAdmin, t.HarnessId);

    public static bool ValidCache(PreparationSection.Cache c) =>
        c.Id is not null && CachePolicy.TryGetValue(c.Id, out var rule) && StorageKnowledge.IsDisplayLabel(c.DisplayName, 60) &&
        c.Kind == rule.Kind && c.EnvVar == rule.EnvVar && c.SharedStore == rule.SharedStore &&
        c.OverrideSuffix == rule.OverrideSuffix && CacheSubdepth(rule, c.DefaultPath) >= 0;

    // The shipped template is the existing read boundary. A new root must be within it,
    // with fewer levels left to walk and the same purpose. Moved overrides stay independent.
    private static int CacheSubdepth(CacheRule rule, string? path)
    {
        if (path == rule.Path) return 0;
        if (!rule.AllowDescendants || path is not { Length: <= 260 } ||
            !path.StartsWith(rule.Path + "\\", StringComparison.Ordinal)) return -1;

        string[] components = path[(rule.Path.Length + 1)..].Split('\\');
        return components.Length <= 2 && components.All(CacheComponent) ? components.Length : -1;
    }

    private static bool CacheComponent(string segment)
    {
        if (segment.Length is 0 or > 48 || !char.IsAsciiLetterOrDigit(segment[0]) ||
            !char.IsAsciiLetterOrDigit(segment[^1]) ||
            !segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return false;
        string name = segment.Split('.', 2)[0].ToUpperInvariant();
        return name is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) ||
                name.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(name[3]));
    }

    public static bool ValidRepositoryRoots(string[]? roots) => Allowed(roots, RepositoryPolicy, 8);

    public static bool ValidSkipNames(string[]? names) => names is { Length: <= 32 } &&
        names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Length &&
        names.All(name => Name(name, allowExtension: false)) && RequiredSkipNames.IsSubsetOf(names);

    public static bool ValidProjectMarkers(string[]? names, int max, bool requireGit = false) =>
        names is not null && names.Length <= max && names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == names.Length &&
        names.All(name => Name(name, allowExtension: true)) &&
        (!requireGit || names.Contains(".git", StringComparer.Ordinal));

    private static bool Allowed(string[]? paths, string[] policy, int max) => paths is not null && paths.Length <= max &&
        paths.Distinct(StringComparer.Ordinal).Count() == paths.Length && paths.All(path => policy.Contains(path, StringComparer.Ordinal));

    private static bool Plain(string? text, int max) =>
        text is not null && text.Length <= max &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or ',' or ';' or ':' or '\'' or '-' or '(' or ')');

    private static bool Name(string? name, bool allowExtension) => name is { Length: > 0 and <= 64 } &&
        (allowExtension && name.StartsWith("*.", StringComparison.Ordinal)
            ? name.Length > 2 && name.Skip(2).All(char.IsAsciiLetterOrDigit)
            : name is not ("." or "..") && name[^1] != '.' &&
                name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'));

    public static IEnumerable<PreparationRoot> Roots(PreparationSection data)
    {
        foreach (var h in data.Harnesses)
        {
            foreach (string marker in h.Markers)
                yield return Root(PathId(h.Id + ":marker", marker), marker, PreparationPurpose.Marker,
                    PreparationTier.AttributeOnly, 0, h.Id);
            foreach (string disk in h.DiskFiles)
                yield return Root(PathId(h.Id + ":disk", disk), disk, PreparationPurpose.DiskImage,
                    PreparationTier.AttributeOnly, 0, h.Id);
            // These narrowly scoped cache roots belong to a particular harness.
            foreach (string cache in h.CacheRoots)
                yield return Root(PathId(h.Id + ":cache", cache), cache, PreparationPurpose.Cache,
                    PreparationTier.Bounded, 6, h.Id);
        }

        foreach (var t in data.TempRoots.Where(t => !t.Excluded))
            yield return Root(t.Id, t.Path, t.HarnessId is null ? PreparationPurpose.WindowsTemporary : PreparationPurpose.ToolTemporary,
                PreparationTier.Direct, 1, t.HarnessId);

        foreach (var c in data.Caches)
        {
            int subdepth = CacheSubdepth(CachePolicy[c.Id], c.DefaultPath);
            yield return Root(c.Id, c.DefaultPath, PreparationPurpose.Cache, PreparationTier.Bounded, 6 - subdepth)
                with { SharedStore = c.SharedStore };

            // The variable adds an independent candidate. The scanner still checks its resolved absolute path.
            if (c.EnvVar is not null)
                yield return new(c.Id + ":override", PreparationPurpose.Cache, PreparationBase.ApprovedCacheOverride,
                    c.OverrideSuffix ?? "", PreparationTier.Bounded, 6, PreparationEvidence.CacheOverride,
                    PreparationCoverage.Planned, SharedStore: c.SharedStore, EnvVar: c.EnvVar, OverrideSuffix: c.OverrideSuffix);
        }

        foreach (string repository in data.RepositoryRoots)
            yield return Root(PathId("repository", repository), repository, PreparationPurpose.Repository,
                PreparationTier.Bounded, 6);
    }

    private static string PathId(string id, string template) =>
        id + ":" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(template)).AsSpan(0, 8));

    private static PreparationRoot Root(string id, string template, PreparationPurpose purpose, PreparationTier tier,
        int depth, string? harness = null)
    {
        int separator = template.IndexOf('\\');
        string prefix = separator < 0 ? template : template[..separator];
        string suffix = separator < 0 ? "" : template[(separator + 1)..];
        PreparationBase root = prefix switch
        {
            "~" or "%USERPROFILE%" => PreparationBase.UserProfile,
            "%LOCALAPPDATA%" => PreparationBase.LocalAppData,
            "%APPDATA%" => PreparationBase.AppData,
            "%TEMP%" => PreparationBase.UserTemp,
            "%SystemRoot%" => PreparationBase.SystemRoot,
            "%SystemDrive%" => PreparationBase.SystemDrive,
            _ => throw new InvalidOperationException("Unrecognised approved base.")
        };
        return new(id, purpose, root, suffix, tier, depth, PreparationEvidence.Catalogue, PreparationCoverage.Planned, harness);
    }
}
