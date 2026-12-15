using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using PoolWatch.Core.Util;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage;

/// <summary>Reads the beta setup's activation record from its protected installation folder.</summary>
internal static partial class BetaInstallGeneration
{
    private const string ActiveMarker = "storage-beta-install.txt";
    private const string DeferredMarker = "storage-beta-pending.txt";
    private const string StageFolder = "at-restart";
    private const int MaxBytes = 256;
    private static readonly string Version = (typeof(BetaInstallGeneration).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+', 2)[0];

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+-beta\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex BetaVersion();

    internal static bool IsBeta(string version) => BetaVersion().IsMatch(version.Split('+', 2)[0]);

    internal static Guid? Read()
    {
        if (!IsBeta(Version) || Environment.ProcessPath is not { } exe || !InstallGuard.IsElevated) return null;
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string install = Path.Combine(programFiles, "PoolWatch");
        if (programFiles.Length == 0 || !NoFollow.SamePath(exe, Path.Combine(install, "app", "PoolWatch.exe"))) return null;

        var places = AdminPlaces.OfThisPc();
        if (places.UserWritable(exe) is not null) return null;
        return ReadMarker(programFiles, install, exe, places, DeferredMarker, deferred: true)
            ?? ReadMarker(programFiles, install, exe, places, ActiveMarker, deferred: false);
    }

    private static Guid? ReadMarker(string programFiles, string install, string exe, AdminPlaces places, string name, bool deferred)
    {
        string marker = Path.Combine(install, name);
        if (PathGuard.FirstLinkBelow(programFiles, marker) is not null)
            throw new IOException("The Storage Watch installation record has an unsafe path.");

        try
        {
            using var handle = NoWaitOpen.OpenToReadNoFollow(marker);
            if (places.UserWritable(marker) is not null || !LinkNative.OnDisk(handle) ||
                !NoFollow.SamePath(NoFollow.FinalPath(handle), marker))
                throw new IOException("The Storage Watch installation record is outside the protected installation.");

            var facts = NoFollow.Query(handle);
            const FileAttributes unsafeAttributes = FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Offline;
            if ((facts.Attributes & unsafeAttributes) != 0 || facts.Links != 1 || facts.Length is <= 0 or > MaxBytes)
                throw new IOException("The Storage Watch installation record could not be read safely.");

            // One extra byte detects growth after the bounded check.
            var data = new byte[(int)facts.Length + 1];
            int total = 0;
            while (total < data.Length)
            {
                int read = RandomAccess.Read(handle, data.AsSpan(total), total);
                if (read == 0) break;
                total += read;
            }
            if (total != facts.Length) throw new IOException("The Storage Watch installation record changed while being read.");
            return Activated(Encoding.ASCII.GetString(data, 0, total), Version, deferred,
                stamp => StageRemains(programFiles, install, stamp), () => ProgramIdentity(programFiles, exe));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static Guid? Activated(string marker, string version, bool deferred, Func<string, bool> stageRemains, Func<string?> programIdentity)
    {
        if (!IsBeta(version)) return null;
        string[] lines = marker.Split('\n');
        if (lines.Length != 4 || !Guid.TryParseExact(lines[0], "N", out var generation) || generation == Guid.Empty ||
            lines[2].Length != 48 || !lines[2].All(Uri.IsHexDigit))
            throw new IOException("The Storage Watch installation record is invalid.");
        if (!string.Equals(lines[1], version, StringComparison.Ordinal)) return null;

        if (deferred)
        {
            string stamp = lines[3];
            if (stamp.Length != 17 || !stamp.All(char.IsAsciiDigit))
                throw new IOException("The Storage Watch installation record has an invalid replacement folder.");
            // Setup queues removal of this folder after the file moves. If any move fails, Windows
            // leaves the folder with that file in it, even if it moved the marker successfully.
            if (stageRemains(stamp)) return null;
        }
        else if (lines[3] != "-")
            throw new IOException("The Storage Watch installation record has an invalid activation type.");

        return string.Equals(programIdentity(), lines[2], StringComparison.OrdinalIgnoreCase) ? generation : null;
    }

    private static string? ProgramIdentity(string programFiles, string exe)
    {
        if (PathGuard.FirstLinkBelow(programFiles, exe) is not null) return null;
        using var program = NoWaitOpen.OpenToReadNoFollow(exe);
        if (!LinkNative.OnDisk(program) || !NoFollow.SamePath(NoFollow.FinalPath(program), exe)) return null;
        var id = NoFollow.Query(program).Id;
        return FormattedIdPart(id.Volume) + FormattedIdPart(id.Low) + FormattedIdPart(id.High);
    }

    private static string FormattedIdPart(ulong part) => $"{(uint)part:x8}{part >> 32:x8}";

    private static bool StageRemains(string programFiles, string install, string stamp)
    {
        string path = Path.Combine(install, StageFolder, stamp);
        if (PathGuard.FirstLinkBelow(programFiles, path) is not null)
            throw new IOException("The Storage Watch replacement has an unsafe path.");
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
