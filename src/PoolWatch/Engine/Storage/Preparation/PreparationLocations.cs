using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal sealed record PreparedLocation(PreparationRoot Rule, string? Path, string? DuplicateOf, string[] Nested);

/// <summary>Expands only validated templates. These strings live solely during a run, never in a report.</summary>
internal sealed class PreparationLocations(string profile, string windows, Func<string, string?> variable)
{
    private const StringComparison Ignore = StringComparison.OrdinalIgnoreCase;

    internal static PreparationLocations Current() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows, Environment.SpecialFolderOption.DoNotVerify),
        Environment.GetEnvironmentVariable);

    private static bool Local(string path) => path.Length is >= 4 and <= 2048 && char.IsAsciiLetter(path[0]) &&
        path[1..3] == @":\" && !path[3..].Any(c => char.IsControl(c) || c is ':' or '/' or '*' or '?' or '%' or '<' or '>' or '|' or '"') &&
        path[3..].Split('\\').All(s => s.Length is > 0 and <= 255 && s.Trim() == s && !s.EndsWith('.'));

    internal string? Base(PreparationBase kind)
    {
        if (kind == PreparationBase.SystemRoot) return Local(windows) ? windows : null;
        if (!Local(profile) || profile.Equals(windows, Ignore) || profile.StartsWith(windows + "\\", Ignore)) return null;
        return kind switch
        {
            PreparationBase.UserProfile => profile,
            PreparationBase.LocalAppData => profile + @"\AppData\Local",
            PreparationBase.AppData => profile + @"\AppData\Roaming",
            PreparationBase.UserTemp => profile + @"\AppData\Local\Temp",
            _ => null
        };
    }

    // An environment value can narrow a search within a recognised cache container. It cannot
    // turn Documents, another profile, an arbitrary drive or a home directory into a cache.
    private string? Override(string? value, string suffix)
    {
        if (string.IsNullOrEmpty(value) || !Local(value) || Base(PreparationBase.UserProfile) is not { } home)
            return null;
        string full = suffix.Length == 0 ? value : value + "\\" + suffix;
        if (!Local(full) || !full.StartsWith(home + "\\", Ignore)) return null;
        string relative = full[(home.Length + 1)..];
        if (relative.StartsWith(@".cache\", Ignore)) return full;
        if (!relative.StartsWith(@"AppData\Local\", Ignore) || relative.Contains(@"\Microsoft\", Ignore) ||
            relative.Contains(@"\Packages\", Ignore)) return null;
        string leaf = Path.GetFileName(full);
        return leaf.Equals("cache", Ignore) || leaf.EndsWith("-cache", Ignore) || leaf.Equals("caches", Ignore)
            ? full : null;
    }

    public string? Resolve(PreparationRoot root)
    {
        if (root.Coverage != PreparationCoverage.Planned) return null;
        if (root.Base == PreparationBase.ApprovedCacheOverride)
            return root.EnvVar is null ? null : Override(variable(root.EnvVar), root.Suffix);
        if (root.Base == PreparationBase.SystemRoot && !root.Suffix.Equals("Temp", Ignore)) return null;
        if (Base(root.Base) is not { } folder) return null;
        if (root.Suffix.Length == 0) return root.Base == PreparationBase.UserTemp ? folder : null;
        string full = folder + "\\" + root.Suffix;
        return Local(full) || (root.Purpose == PreparationPurpose.DiskImage && Local(full.Replace(@"\*\", @"\candidate\")))
            ? full : null;
    }

    internal Dictionary<string, PreparedLocation> Build(IEnumerable<PreparationRoot> rules)
    {
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, PreparedLocation>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var path = Resolve(rule);
            string? first = null;
            if (path is not null && !owners.TryAdd(path, rule.Id)) first = owners[path];
            map.Add(rule.Id, new(rule, path, first, []));
        }
        foreach (var item in map.Values.ToArray())
        {
            if (item.Path is not { } parent || item.DuplicateOf is not null) continue;
            map[item.Rule.Id] = item with { Nested = owners.Keys.Where(child => child.StartsWith(parent + "\\", Ignore)).ToArray() };
        }
        return map;
    }
}
