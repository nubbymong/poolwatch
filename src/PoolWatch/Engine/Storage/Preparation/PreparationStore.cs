using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage.Preparation;

internal enum PreparationLoad { Pending, Saved, Corrupt, Unavailable }
internal readonly record struct SavedPreparation(PreparationLoad State, PreparationRun? Run = null);
internal interface IPreparationStore
{
    SavedPreparation Load();
    bool Save(PreparationRun run, bool replaceCorrupt = false);
}

/// <summary>One protected receipt per Windows account. Never infer consent from setup, a receipt or a staged file.</summary>
internal sealed class PreparationStore : IPreparationStore
{
    private const int MaxBytes = 256 * 1024;
    private static readonly Lock Gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Strict)
    {
        MaxDepth = 12, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                info =>
                {
                    // A truncated checkpoint must never acquire default values that permit more work.
                    if (info.Kind != JsonTypeInfoKind.Object) return;
                    foreach (var property in info.Properties)
                        if (property.Set is not null) property.IsRequired = true;
                }
            }
        }
    };
    private sealed record Envelope(int Version, string Account, Guid Installation, PreparationRun Run);

    private readonly AppPaths _paths;
    private readonly Func<string?> _account;
    private readonly Func<Guid?> _installation;
    private string? _key;
    private Guid? _generation;
    private string? _stamp;
    private PreparationLoad _state = PreparationLoad.Unavailable;
    internal string Baseline { get; private set; } = "";
    internal string FilePath { get; private set; } = "";
    private string Withdrawn => FilePath + ".withdrawn";

    public PreparationStore(AppPaths paths) : this(paths,
        () => WindowsStorageDiscoveryReads.IsInteractiveAccount() ? Interop.CurrentUser()?.Value : null,
        BetaInstallGeneration.Read) { }

    internal PreparationStore(AppPaths paths, Func<string?> account, Func<Guid?> installation) =>
        (_paths, _account, _installation) = (paths, account, installation);

    private string? AccountKey() => _account() is { Length: > 0 and <= 256 } id
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("PoolWatch Storage Watch account\n" + id))) : null;

    private bool Current() => _key is not null && AccountKey() == _key && _installation() == _generation;
    private bool Bound(Envelope? e) => e is { Version: 1, Run: { } r } && e.Account == _key &&
        e.Installation == _generation && r.Valid();

    public SavedPreparation Load()
    {
        lock (Gate)
        {
            _state = PreparationLoad.Unavailable;
            try
            {
                _key = AccountKey();
                _generation = _installation();
                if (_key is null || _generation is null || _generation == Guid.Empty) return new(_state);
                Baseline = Path.Combine(_paths.DataRoot, $"storage-baseline-{_key}.json");
                FilePath = Path.Combine(_paths.DataRoot, $"storage-preparation-{_key}.json");
                if (!ResetBeforeAcknowledgement() || !Current()) return new(_state);
                // A power loss after flush and before rename leaves a non-authoritative staging file.
                Remove(FilePath + ".tmp");
                byte[]? data = Read(FilePath, MaxBytes);
                _stamp = Stamp(data);
                if (!Current()) return new(_state);
                if (Read(Withdrawn, 1) is not null || Read(Withdrawn + ".tmp", 1) is not null)
                    return new(_state = PreparationLoad.Corrupt);
                if (data is null) return new(_state = PreparationLoad.Pending);
                _state = PreparationLoad.Corrupt;
                if (data.Length is 0 or > MaxBytes) return new(_state);
                var envelope = JsonSerializer.Deserialize<Envelope>(data, Json);
                if (!Bound(envelope)) return new(_state);
                return new(_state = PreparationLoad.Saved, envelope!.Run);
            }
            catch (Exception error) when (Expected(error)) { return new(_state); }
        }
    }

    public bool Save(PreparationRun run, bool replaceCorrupt = false)
    {
        lock (Gate)
        {
            try
            {
                if (_state == PreparationLoad.Unavailable || (_state == PreparationLoad.Corrupt && !replaceCorrupt) ||
                    !Current() || !run.Valid()) return false;
                bool withdrawing = run.Status == PreparationStatus.Cancelled || run.Pause == PreparationPause.User;
                // Reject a stale writer before creating any side file. A locked checkpoint still
                // needs a durable stop, since otherwise the next launch could resume old work.
                try
                {
                    if (_stamp != Stamp(Read(FilePath, MaxBytes))) return false;
                }
                catch (Exception error) when (withdrawing && _stamp is not null && Expected(error))
                {
                    Replace(Withdrawn, "1");
                    return false;
                }
                if (withdrawing) Replace(Withdrawn, "1");
                else if (!replaceCorrupt && (Read(Withdrawn, 1) is not null || Read(Withdrawn + ".tmp", 1) is not null))
                    return false;
                var record = new Envelope(1, _key!, _generation!.Value, run);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(record, Json);
                if (bytes.Length > MaxBytes) return false;
                Replace(FilePath, Encoding.UTF8.GetString(bytes));
                _stamp = Stamp(bytes);
                if (withdrawing || replaceCorrupt)
                {
                    Remove(Withdrawn + ".tmp");
                    Remove(Withdrawn);
                }
                _state = PreparationLoad.Saved;
                return Current();
            }
            catch (Exception error) when (Expected(error)) { return false; }
        }
    }

    private bool ResetBeforeAcknowledgement()
    {
        string receipt = Baseline + ".generation";
        string expected = _generation!.Value.ToString("N");
        byte[]? data = Read(receipt, 32);
        if (data is not null)
        {
            string recorded = Encoding.ASCII.GetString(data);
            if (!Guid.TryParseExact(recorded, "N", out var id) || id == Guid.Empty || recorded != id.ToString("N"))
                return false;
            if (recorded == expected) return true;
        }

        // A retry is idempotent. Never acknowledge an incomplete reset. Only these exact records
        // belong to this account. User exports, reports and guard recovery are deliberately separate.
        foreach (string path in new[] { Baseline, Baseline + ".previous", FilePath, FilePath + ".previous", Withdrawn })
        {
            if (!Current()) return false;
            Remove(path + ".tmp");
            Remove(path);
        }
        // Older beta writers used a random suffix. Only accept their exact staging convention.
        string root = _paths.Guard.CheckReal(_paths.DataRoot);
        string prefix = Path.GetFileName(Baseline) + ".";
        int examined = 0;
        foreach (string path in Directory.EnumerateFiles(root, prefix + "*.tmp", SearchOption.TopDirectoryOnly))
        {
            if (++examined > 128 || !Current()) return false;
            string name = Path.GetFileName(path);
            if (name.Length == prefix.Length + 36 && name.StartsWith(prefix, StringComparison.Ordinal) &&
                name.EndsWith(".tmp", StringComparison.Ordinal) &&
                Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _)) Remove(path);
        }
        if (!Current()) return false;
        Replace(receipt, expected);
        return true;
    }

    private void Replace(string path, string contents)
    {
        Remove(path + ".tmp");
        DurableFile.Replace(_paths.Guard, path, contents,
            open: (file, _, access, share, append) => NoWaitOpen.Open(file, FileMode.CreateNew, access, share, append));
    }

    private void Remove(string path)
    {
        try
        {
            using var handle = NoWaitOpen.OpenForReadAndRenameNoFollow(_paths.Guard.CheckReal(path));
            _ = SafeLength(handle, path);
            if (!NoFollow.DeleteOnClose(handle)) throw new IOException();
        }
        catch (FileNotFoundException) { }
    }

    private static long SafeLength(SafeFileHandle handle, string path)
    {
        var facts = NoFollow.Query(handle);
        const FileAttributes disallowed = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline;
        if (!LinkNative.OnDisk(handle) || !NoFollow.SamePath(NoFollow.FinalPath(handle), path) ||
            (facts.Attributes & disallowed) != 0 || facts.Links != 1 || facts.Length < 0) throw new IOException();
        return facts.Length;
    }

    private byte[]? Read(string path, int limit)
    {
        try
        {
            using var handle = NoWaitOpen.OpenToReadNoFollow(_paths.Guard.CheckReal(path));
            long length = SafeLength(handle, path);
            if (length > limit) return new byte[limit + 1];
            byte[] result = new byte[(int)length];
            int used = 0;
            while (used < result.Length)
            {
                int read = RandomAccess.Read(handle, result.AsSpan(used), used);
                if (read <= 0) throw new IOException();
                used += read;
            }
            if (NoFollow.Query(handle).Length != length) throw new IOException();
            return result;
        }
        catch (FileNotFoundException) { return null; }
    }

    private static string? Stamp(byte[]? data) => data is null ? null : Convert.ToHexString(SHA256.HashData(data));
    private static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or
        Win32Exception or ArgumentException or NotSupportedException or InvalidOperationException or JsonException;
}
