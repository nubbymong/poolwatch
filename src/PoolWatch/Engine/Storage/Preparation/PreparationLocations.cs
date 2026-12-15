using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Engine.Storage.Preparation;

internal sealed record PreparedLocation(PreparationRoot Rule, string? Path, string? DuplicateOf, string[] Nested,
    string? ApprovedBase = null, bool CrossCategoryOverlap = false, bool WildcardExclusion = false, bool OverrideConfigured = false);

/// <summary>Expands only validated templates. These strings live solely during a run, never in a report.</summary>
internal sealed class PreparationLocations(string profile, string windows, Func<string, string?> variable,
    string? localAppData = null, string? appData = null)
{
    private const StringComparison Ignore = StringComparison.OrdinalIgnoreCase;

    internal static PreparationLocations Current()
    {
        var environment = UserEnvironment.Read();
        const Environment.SpecialFolderOption mode = Environment.SpecialFolderOption.DoNotVerify;
        return new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, mode),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows, mode),
            name => environment.GetValueOrDefault(name),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, mode),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, mode));
    }

    private static bool Local(string path) => path.Length is >= 4 and <= 2048 && char.IsAsciiLetter(path[0]) &&
        path[1..3] == @":\" && !path[3..].Any(c => char.IsControl(c) || c is ':' or '/' or '*' or '?' or '%' or '<' or '>' or '|' or '"' or '~') &&
        path[3..].Split('\\').All(s => s.Length is > 0 and <= 255 && s.Trim() == s && !s.EndsWith('.') &&
            StorageDiscoveryPath.Relative(s));

    internal string? Base(PreparationBase kind)
    {
        if (kind == PreparationBase.SystemRoot) return Local(windows) ? windows : null;
        if (!Local(profile) || profile.Equals(windows, Ignore) || profile.StartsWith(windows + "\\", Ignore)) return null;
        return kind switch
        {
            PreparationBase.UserProfile => profile,
            PreparationBase.LocalAppData => Standard(localAppData, profile + @"\AppData\Local"),
            PreparationBase.AppData => Standard(appData, profile + @"\AppData\Roaming"),
            PreparationBase.UserTemp => Temp(),
            _ => null
        };
    }

    private static string? Standard(string? actual, string expected) =>
        actual is null ? expected : actual.Equals(expected, Ignore) ? actual : null;

    private string? Temp()
    {
        if (Base(PreparationBase.LocalAppData) is not { } local) return null;
        string? actual = variable("TEMP");
        if (string.IsNullOrEmpty(actual)) return local + "\\Temp";
        return Local(actual) && Below(actual, local) && Path.GetFileName(actual).Equals("Temp", Ignore) ? actual : null;
    }

    // A cache variable can narrow a search within a recognised user-owned cache container.
    private string? Override(string? value, string suffix)
    {
        if (string.IsNullOrEmpty(value) || !Local(value) || Base(PreparationBase.UserProfile) is not { } home)
            return null;
        string full = suffix.Length == 0 ? value : value + "\\" + suffix;
        if (!Local(full) || !Below(full, home)) return null;
        string relative = full[(home.Length + 1)..];
        if (relative.StartsWith(@".cache\", Ignore)) return full;
        if (Base(PreparationBase.LocalAppData) is not { } local || !Below(full, local) ||
            relative.Contains(@"\Microsoft\", Ignore) || relative.Contains(@"\Packages\", Ignore))
            return null;
        string leaf = Path.GetFileName(full);
        return leaf.Equals("cache", Ignore) || leaf.EndsWith("-cache", Ignore) || leaf.Equals("caches", Ignore) ? full : null;
    }

    public string? Resolve(PreparationRoot root) => Resolve(root, OverrideValue(root));

    private string? OverrideValue(PreparationRoot root) =>
        root.Base == PreparationBase.ApprovedCacheOverride && root.EnvVar is { } name ? variable(name) : null;

    private string? Resolve(PreparationRoot root, string? overrideValue)
    {
        if (root.Coverage != PreparationCoverage.Planned) return null;
        if (root.Base == PreparationBase.ApprovedCacheOverride)
            return Override(overrideValue, root.Suffix);
        if (root.Base == PreparationBase.SystemRoot && !root.Suffix.Equals("Temp", Ignore)) return null;
        if (Base(root.Base) is not { } folder) return null;
        if (root.Suffix.Length == 0) return root.Base == PreparationBase.UserTemp ? folder : null;
        string full = folder + "\\" + root.Suffix;
        if (Local(full)) return full;
        int star = full.IndexOf('*');
        return root.Purpose is PreparationPurpose.Cache or PreparationPurpose.DiskImage &&
            star > 3 && star == full.LastIndexOf('*') && full[star - 1] == '\\' &&
            star + 1 < full.Length && full[star + 1] == '\\' && Local(full.Replace('*', 'x')) ? full : null;
    }

    internal Dictionary<string, PreparedLocation> Build(IEnumerable<PreparationRoot> rules, Func<char, string?>? device = null)
    {
        var owners = new Dictionary<(int Group, string Path), PreparedLocation>();
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        var map = new Dictionary<string, PreparedLocation>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            string? overrideValue = OverrideValue(rule);
            string? path = Resolve(rule, overrideValue);
            string? approval = rule.Base == PreparationBase.ApprovedCacheOverride ? path : Base(rule.Base);
            var location = new PreparedLocation(rule, path, null, [], approval, OverrideConfigured: !string.IsNullOrEmpty(overrideValue));
            if (path is not null)
            {
                char letter = char.ToUpperInvariant(path[0]);
                string key = (device?.Invoke(letter) ?? letter.ToString()) + path[2..];
                keys.Add(rule.Id, key);
                var identity = (Group(rule.Purpose), key.ToUpperInvariant());
                if (!owners.TryAdd(identity, location))
                {
                    var first = owners[identity];
                    location = location with { DuplicateOf = first.Rule.Id, CrossCategoryOverlap = first.Rule.Purpose != rule.Purpose };
                }
            }
            map.Add(rule.Id, location);
        }

        foreach (var owner in owners.Values)
        {
            string path = owner.Path!;
            string key = keys[owner.Rule.Id];
            var nested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool wildcard = false;
            foreach (var other in owners.Values)
            {
                if (other == owner || Group(other.Rule.Purpose) != Group(owner.Rule.Purpose)) continue;
                string childKey = keys[other.Rule.Id];
                int star = other.Path!.IndexOf('*');
                if (star >= 0 && key.Contains('*')) continue;
                int deviceLength = childKey.Length - (other.Path.Length - 2);
                if (star >= 0) childKey = childKey[..(deviceLength + star - 3)];
                if (!Below(childKey, key) && !(star >= 0 && childKey.Equals(key, Ignore)) &&
                    !BelowWildcard(childKey, key)) continue;

                // A wildcard's matching set is unknown until it runs. Its container stays out of the enclosing root.
                wildcard |= star >= 0;
                nested.Add(path[..2] + childKey[deviceLength..]);
            }
            map[owner.Rule.Id] = owner with { Nested = [.. nested.Order(StringComparer.OrdinalIgnoreCase)], WildcardExclusion = wildcard };
        }
        return map;
    }

    private static int Group(PreparationPurpose purpose) => purpose switch
    {
        PreparationPurpose.Marker => 1,
        PreparationPurpose.Repository => 2,
        _ => 0
    };

    private static bool Below(string child, string parent) =>
        child.Length > parent.Length && child.StartsWith(parent, Ignore) && child[parent.Length] == '\\';

    private static bool BelowWildcard(string child, string parent)
    {
        int star = parent.IndexOf('*');
        if (star < 0 || !child.AsSpan().StartsWith(parent.AsSpan(0, star), Ignore)) return false;
        int end = child.IndexOf('\\', star);
        if (end <= star) return false;
        string remainder = child[end..], suffix = parent[(star + 1)..];
        return remainder.Equals(suffix, Ignore) || Below(remainder, suffix);
    }
}
