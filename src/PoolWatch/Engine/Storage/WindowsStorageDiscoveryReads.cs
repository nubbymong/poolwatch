using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage;

internal sealed class WindowsStorageDiscoveryReads : IStorageDiscoveryReads
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string PackageRepository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private const string WslKey = @"Software\Microsoft\Windows\CurrentVersion\Lxss";
    private const int Success = 0, FileNotFound = 2, PathNotFound = 3, MoreData = 234, NoMoreItems = 259;
    private const int KeyQueryValue = 0x0001, RegOptionOpenLink = 0x00000008;
    private const uint RegSz = 1, RegExpandSz = 2, RegDword = 4, RegLink = 6;
    private const uint PackageFilterHead = 0x00000010;
    private const uint UnwantedPackageProperties = 0x00010007; // Development, bundle, resource and framework.
    private static readonly (RegistryHive Hive, RegistryView View)[] UninstallViews =
    [
        (RegistryHive.CurrentUser, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry64),
        (RegistryHive.LocalMachine, RegistryView.Registry32)
    ];

    internal static bool IsInteractiveAccount()
    {
        // The registered shell belongs to this desktop's sign-in, including in a remote session.
        nint shell = GetShellWindow();
        if (shell == 0 || GetWindowThreadProcessId(shell, out int pid) == 0 || pid <= 0) return false;
        using var process = SafeProcess.Open(pid, NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION);
        return process is not null && ProcessAccount(NativeMethods.GetCurrentProcess()) is { } account &&
            ProcessAccount(process.Handle) is { } shellAccount && account.Equals(shellAccount) && GetShellWindow() == shell &&
            GetWindowThreadProcessId(shell, out int currentPid) != 0 && currentPid == pid;
    }

    private static unsafe SecurityIdentifier? ProcessAccount(nint process)
    {
        if (!NativeMethods.OpenProcessToken(process, NativeMethods.TOKEN_QUERY, out nint token)) return null;
        try
        {
            const int tokenUser = 1;
            byte* buffer = stackalloc byte[256];
            if (!NativeMethods.GetTokenInformation(token, tokenUser, buffer, 256, out int size) || size < nint.Size)
                return null;
            nint sid = *(nint*)buffer; // TOKEN_USER.User.Sid
            return sid == 0 ? null : new SecurityIdentifier(sid);
        }
        catch (ArgumentException) { return null; }
        finally { NativeMethods.CloseHandle(token); }
    }

    public string WindowsDirectory => Environment.SystemDirectory;

    public IEnumerable<DriveFact> FixedDrives(StorageDiscoveryBudget budget) => StorageDiscoveryDisk.FixedDrives(budget);

    public IEnumerable<LinuxRegistration> WslRegistrations(StorageDiscoveryBudget budget)
    {
        using var parent = OpenRoot(RegistryHive.CurrentUser, RegistryView.Registry64, WslKey, budget);
        if (parent is null) yield break;
        foreach (string name in Subkeys(parent.Handle, 32, budget))
        {
            if (!Guid.TryParseExact(name, "B", out _)) continue;
            using var key = OpenChild(parent.Handle, name, budget);
            if (key is null || Value(key, "DistributionName", 100, budget) is not { } distro) continue;
            yield return new(distro, Dword(key, "Version", budget));
        }
    }

    public IEnumerable<UninstallRegistration> UninstallEntries(IReadOnlySet<string> selectedNames, StorageDiscoveryBudget budget)
    {
        if (selectedNames.Count == 0) yield break;
        foreach (var (hive, view) in UninstallViews)
        {
            using var parent = OpenRoot(hive, view, UninstallKey, budget);
            if (parent is null) continue;
            foreach (string name in Subkeys(parent.Handle, 512, budget))
            {
                using var key = OpenChild(parent.Handle, name, budget);
                if (key is null || Value(key, "DisplayName", 128, budget) is not { } title || !selectedNames.Contains(title) ||
                    Value(key, "Publisher", 96, budget) is not { } publisher) continue;
                yield return new(title, publisher, Value(key, "InstallLocation", 512, budget), Value(key, "InstallDate", 8, budget));
            }
        }
    }

    public IEnumerable<PackagedRegistration> RegisteredPackages(string family, StorageDiscoveryBudget budget)
    {
        // This AppModel API looks up a family, for the current user only. It does not enumerate other users or stage a package.
        string[] packages = PackageNames(family, budget);
        if (packages.Length == 0) yield break;
        using var repository = OpenRoot(RegistryHive.CurrentUser, RegistryView.Registry64, PackageRepository, budget, optional: true);
        foreach (string package in packages)
        {
            budget.Check();
            if (PackageLocation(package, budget) is { } path)
                yield return new(package, path, PackageDate(repository, package, budget));
        }
    }

    public IEnumerable<string> NpmPrefixes(StorageDiscoveryBudget budget)
    {
        budget.Check();
        var roaming = FolderPath(Environment.SpecialFolder.ApplicationData);
        if (WindowsStorageDiscovery.TryChild(roaming, "npm", budget, out string prefix)) yield return prefix;

        using var environment = OpenRoot(RegistryHive.CurrentUser, RegistryView.Registry64, "Environment", budget);
        if (environment is null) yield break;
        string? configured = Value(environment.Handle, "NPM_CONFIG_PREFIX", 512, budget, out uint? kind);
        if (kind.HasValue && ResolveNpmPrefix(configured, kind == RegExpandSz, FolderPath, budget) is { } resolved)
            yield return resolved;
    }

    internal static string? ResolveNpmPrefix(string? value, bool expandable, Func<Environment.SpecialFolder, string?> folderPath,
        StorageDiscoveryBudget budget)
    {
        if (expandable && value is not null && value.StartsWith('%'))
        {
            int end = value.IndexOf('%', 1);
            if (end > 0 && (end + 1 == value.Length || value[end + 1] == '\\'))
            {
                // Use Windows' known folders for these three leading variables. The rest of the path is literal.
                Environment.SpecialFolder? folder = value[1..end].ToUpperInvariant() switch
                {
                    "APPDATA" => Environment.SpecialFolder.ApplicationData,
                    "LOCALAPPDATA" => Environment.SpecialFolder.LocalApplicationData,
                    "USERPROFILE" => Environment.SpecialFolder.UserProfile,
                    _ => null
                };
                if (folder is { } id && StorageDiscoveryPath.Full(folderPath(id), out string root))
                    value = end + 1 == value.Length ? root : root.TrimEnd('\\') + value[(end + 1)..];
            }
        }
        if (StorageDiscoveryPath.Full(value, out string prefix)) return prefix;
        budget.Incomplete();
        return null;
    }

    public string? KnownFolder(string key)
    {
        var folder = key switch
        {
            "userProfile" => Environment.SpecialFolder.UserProfile,
            "localAppData" => Environment.SpecialFolder.LocalApplicationData,
            _ => (Environment.SpecialFolder?)null
        };
        return folder is { } id ? FolderPath(id) : null;
    }

    private static string FolderPath(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    public StorageDiscoveryFile? FileAt(string path, StorageDiscoveryBudget budget, int maxBytes = 0) =>
        StorageDiscoveryDisk.FileAt(path, budget, maxBytes);

    private static RegistryKey? OpenRoot(RegistryHive hive, RegistryView view, string path, StorageDiscoveryBudget budget, bool optional = false)
    {
        budget.Check();
        try
        {
            using var registry = RegistryKey.OpenBaseKey(hive, view);
            var key = registry.OpenSubKey(path, writable: false);
            if (key is null) return null;
            bool use = false;
            try
            {
                string? sid = hive == RegistryHive.CurrentUser ? Interop.CurrentUser()?.Value : null;
                use = IsExpectedRegistryRoot(EnvironmentNative.KeyName(key.Handle), hive, view, path, sid, Environment.Is64BitOperatingSystem);
                // Verify the root after the system's registry redirections, before reading any values through it.
                return use ? key : null;
            }
            finally
            {
                if (!use)
                {
                    key.Dispose();
                    if (!optional) budget.Incomplete();
                }
            }
        }
        catch (Exception ex) when (StorageDiscoveryBudget.ReadFailure(ex))
        {
            if (!optional) budget.Incomplete();
            return null;
        }
    }

    internal static bool IsExpectedRegistryRoot(string? actual, RegistryHive hive, RegistryView view, string path,
        string? currentSid, bool is64BitWindows)
    {
        if (actual is null) return false;
        if (hive == RegistryHive.LocalMachine)
        {
            const string software = @"Software\";
            if (view == RegistryView.Registry32 && is64BitWindows && path.StartsWith(software, StringComparison.OrdinalIgnoreCase))
                path = @"Software\WOW6432Node\" + path[software.Length..];
            return actual.Equals(@"\REGISTRY\MACHINE\" + path, StringComparison.OrdinalIgnoreCase);
        }
        if (hive != RegistryHive.CurrentUser || currentSid is null) return false;
        string user = @"\REGISTRY\USER\" + currentSid;
        return actual.Equals(user + "\\" + path, StringComparison.OrdinalIgnoreCase) ||
            path == PackageRepository &&
            actual.Equals(user + @"_Classes\" + path[@"Software\Classes\".Length..], StringComparison.OrdinalIgnoreCase);
    }

    private static SafeRegistryHandle? OpenChild(SafeRegistryHandle root, string name, StorageDiscoveryBudget budget, bool optional = false)
    {
        budget.Check();
        int status = RegOpenKeyExW(root, name, RegOptionOpenLink, KeyQueryValue, out var handle);
        if (status == Success && !handle.IsInvalid) return handle;
        handle.Dispose();
        if (!optional && status is not (FileNotFound or PathNotFound)) budget.Incomplete();
        return null;
    }

    private static IEnumerable<string> Subkeys(SafeRegistryHandle key, uint limit, StorageDiscoveryBudget budget)
    {
        for (uint index = 0; index <= limit; index++)
        {
            budget.Check();
            int status = KeyName(key, index, out string name);
            if (status == NoMoreItems) yield break;
            if (status != Success || index == limit)
            {
                budget.Incomplete();
                yield break;
            }
            yield return name;
        }
    }

    private static unsafe int KeyName(SafeRegistryHandle key, uint index, out string name)
    {
        char* buffer = stackalloc char[256];
        uint length = 256;
        int status = RegEnumKeyExW(key, index, buffer, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        name = status == Success && length is > 0 and < 256 ? new string(buffer, 0, (int)length) : "";
        return status == Success && name.Length == 0 ? MoreData : status;
    }

    private static string? Value(SafeRegistryHandle key, string name, int maxLength, StorageDiscoveryBudget budget) =>
        Value(key, name, maxLength, budget, out _);

    private static unsafe string? Value(SafeRegistryHandle key, string name, int maxLength, StorageDiscoveryBudget budget, out uint? kind)
    {
        budget.Check();
        char* text = stackalloc char[maxLength + 1];
        uint bytes = (uint)((maxLength + 1) * sizeof(char));
        int status = RegQueryValueExW(key, name, IntPtr.Zero, out uint type, text, ref bytes);
        kind = status == Success ? type : null;
        if (status != Success)
        {
            if (status is not (FileNotFound or PathNotFound)) budget.Incomplete();
            return null;
        }
        if (type is not (RegSz or RegExpandSz) || bytes == 0 || bytes % sizeof(char) != 0 || bytes > (maxLength + 1) * sizeof(char))
            return null;
        var value = new ReadOnlySpan<char>(text, (int)(bytes / sizeof(char)));
        if (value[^1] == '\0') value = value[..^1];
        return value.Length <= maxLength && value.IndexOf('\0') < 0 ? new string(value) : null;
    }

    private static unsafe int? Dword(SafeRegistryHandle key, string name, StorageDiscoveryBudget budget)
    {
        budget.Check();
        uint bytes = sizeof(int);
        int value = 0;
        int status = RegQueryValueExW(key, name, IntPtr.Zero, out uint type, &value, ref bytes);
        if (status == Success && type == RegDword && bytes == sizeof(int)) return value;
        if (status is not (Success or FileNotFound or PathNotFound)) budget.Incomplete();
        return null;
    }

    private static unsafe DateOnly? PackageDate(RegistryKey? repository, string name, StorageDiscoveryBudget budget)
    {
        // This is the package registry key's last write, which can reflect servicing or an update.
        if (repository is null || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) return null;
        using var key = OpenChild(repository.Handle, name, budget, optional: true);
        if (key is null) return null;
        budget.Check();
        uint size = 0;
        if (RegQueryValueExW(key, "SymbolicLinkValue", IntPtr.Zero, out uint type, null, ref size) == Success && type == RegLink)
            return null;
        budget.Check();
        if (RegQueryInfoKeyW(key, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out long written) != Success || written <= 0) return null;
        try { return DateOnly.FromDateTime(DateTime.FromFileTimeUtc(written)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static unsafe string[] PackageNames(string family, StorageDiscoveryBudget budget)
    {
        const uint maxPackages = 16, maxChars = maxPackages * 256;
        budget.Check();
        uint packages = maxPackages, chars = maxChars;
        char* text = stackalloc char[(int)maxChars];
        char** names = stackalloc char*[(int)maxPackages];
        uint* properties = stackalloc uint[(int)maxPackages];
        int status = FindPackagesByPackageFamily(family, PackageFilterHead, ref packages, names, ref chars, text, properties);
        if (status != Success || packages > maxPackages || chars > maxChars)
        {
            budget.Incomplete();
            return [];
        }

        var found = new List<string>();
        for (int i = 0; i < packages; i++)
        {
            budget.Check();
            if ((properties[i] & UnwantedPackageProperties) != 0) continue;
            char* start = names[i];
            if (start < text || start >= text + chars)
            {
                budget.Incomplete();
                continue;
            }
            var remaining = new ReadOnlySpan<char>(start, (int)(text + chars - start));
            int end = remaining.IndexOf('\0');
            if (end is > 0 and <= 255) found.Add(new string(remaining[..end]));
            else budget.Incomplete();
        }
        return [.. found];
    }

    private static unsafe string? PackageLocation(string name, StorageDiscoveryBudget budget)
    {
        const int max = 513;
        budget.Check();
        char* buffer = stackalloc char[max];
        uint length = max;
        int status = GetPackagePathByFullName(name, ref length, buffer);
        if (status == Success && length is > 1 and <= max && buffer[length - 1] == '\0')
            return new string(buffer, 0, (int)length - 1);
        budget.Incomplete();
        return null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyExW(SafeRegistryHandle key, string subkey, int options, int access, out SafeRegistryHandle opened);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern unsafe int RegEnumKeyExW(SafeRegistryHandle key, uint index, char* name, ref uint nameChars,
        IntPtr reserved, IntPtr className, IntPtr classChars, IntPtr writtenAt);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe int RegQueryValueExW(SafeRegistryHandle key, string value, IntPtr reserved, out uint type,
        void* data, ref uint bytes);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern int RegQueryInfoKeyW(SafeRegistryHandle key, IntPtr className, IntPtr classChars, IntPtr reserved,
        IntPtr subkeys, IntPtr maxSubkeyChars, IntPtr maxClassChars, IntPtr values, IntPtr maxValueNameChars,
        IntPtr maxValueBytes, IntPtr securityBytes, out long written);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe int FindPackagesByPackageFamily(string family, uint filters, ref uint count, char** fullNames,
        ref uint chars, char* buffer, uint* properties);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe int GetPackagePathByFullName(string fullName, ref uint chars, char* path);
}
