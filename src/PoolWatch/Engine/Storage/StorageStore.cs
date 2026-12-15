using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage;

internal interface IStorageStore
{
    bool AccountUnavailable => false;
    bool LoadFailed => false;
    bool CanStartAgain => true;
    StorageBaseline Load();
    bool Save(StorageBaseline state);
    bool TryStartAgain() => false;
}

/// <summary>The one-off baseline for this Windows account in the protected data folder.</summary>
internal sealed class StorageStore : IStorageStore
{
    private const int Version = 1;
    private const int MaxBytes = 64 * 1024;
    private const int MaxDepth = 10;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = MaxDepth,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    private sealed record Checkpoint(int Version, StorageBaseline Baseline);
    private readonly record struct CheckpointStamp(NoFollow.FileId Id, string Digest);

    private readonly AppPaths _paths;
    private readonly Func<StorageDiscoveryBudget, StorageInstallationCatalogue?> _catalogue;
    private readonly Func<Guid?> _readGeneration;
    private StorageKnowledge? _knowledge;
    private CheckpointStamp? _stamp;
    private Guid? _generation;
    private bool _canStartAgain;
    internal string? FilePath { get; }
    public bool AccountUnavailable => FilePath is null;
    public bool LoadFailed { get; private set; }
    public bool CanStartAgain => _canStartAgain && _stamp is not null;

    public StorageStore(AppPaths paths, StorageInstallationCatalogue? initialCatalogue)
        : this(paths, WindowsStorageDiscoveryReads.IsInteractiveAccount() ? Interop.CurrentUser()?.Value : null,
            _ => initialCatalogue, BetaInstallGeneration.Read) { }

    // Tests supply a fictional account identity. The original identity is never written to disk.
    internal StorageStore(AppPaths paths, string? account, Func<StorageDiscoveryBudget, StorageInstallationCatalogue?>? catalogue = null,
        Func<Guid?>? readGeneration = null)
    {
        _paths = paths;
        _catalogue = catalogue ?? (budget => StorageCatalogueUpdates.LoadActive(paths, budget));
        _readGeneration = readGeneration ?? (() => null);
        if (account is not { Length: > 0 and <= 256 })
        {
            LoadFailed = true;
            return;
        }

        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes("PoolWatch Storage Watch account\n" + account));
        FilePath = Path.Combine(paths.DataRoot, "storage-baseline-" + Convert.ToHexString(key) + ".json");
    }

    public StorageBaseline Load()
    {
        lock (Gate)
        {
            if (FilePath is not string file || !PrepareGeneration(file))
            {
                _stamp = null;
                _knowledge = null;
                _canStartAgain = false;
                LoadFailed = true;
                return new StorageBaseline();
            }
            var state = ReadCheckpoint(null, out bool failed, out _stamp);
            if (!IsCurrentGeneration())
            {
                _stamp = null;
                _knowledge = null;
                _canStartAgain = false;
                LoadFailed = true;
                return new StorageBaseline();
            }
            LoadFailed = failed;
            _canStartAgain = failed || state?.Step == StorageStep.Confirmed;
            return state ?? new StorageBaseline();
        }
    }

    public bool Save(StorageBaseline state)
    {
        if (FilePath is not string file || state is null || !StorageReview.IsValid(state)) return false;

        lock (Gate)
        {
            // A failed load returned a blank flow. Preserve the previous checkpoint until a fresh load succeeds.
            if (LoadFailed || !IsCurrentGeneration()) return false;
            var currentKnowledge = state.Inventory?.Knowledge ?? state.Environment?.Knowledge;
            var previous = ReadCheckpoint(currentKnowledge, out bool readFailed, out var observed);
            if (readFailed || observed != _stamp) return false;

            string? created = null;
            try
            {
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(new Checkpoint(Version, state), JsonOptions);
                if (json.Length > MaxBytes) return false;
                // Accept a repeated write to a confirmed baseline only when it has the same contents.
                if (previous is { Step: StorageStep.Confirmed })
                    return observed is { } saved && saved == Stamp(saved.Id, json);

                _paths.Guard.CheckReal(file);
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                CheckpointStamp written;
                using (var stream = NoWaitOpen.Open(_paths.Guard.CheckReal(temporary), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    created = temporary;
                    stream.Write(json);
                    stream.Flush(flushToDisk: true);
                    written = Stamp(NoFollow.Query(stream.SafeFileHandle).Id, json);
                }
                NoWaitOpen.FailIfOpenWouldWait(_paths.Guard.CheckReal(file));
                if (!IsCurrentGeneration()) return false;
                File.Move(_paths.Guard.CheckReal(temporary), _paths.Guard.CheckReal(file), overwrite: true);
                created = null;
                _stamp = written;
                _knowledge = currentKnowledge ?? _knowledge;
                _canStartAgain = state.Step == StorageStep.Confirmed;
                return true;
            }
            catch (Exception error) when (FileOrJsonError(error))
            {
                return false;
            }
            finally
            {
                if (created is not null)
                {
                    try { File.Delete(_paths.Guard.CheckReal(created)); }
                    catch (Exception error) when (FileOrJsonError(error)) { }
                }
            }
        }
    }

    public bool TryStartAgain()
    {
        if (FilePath is not string file) return false;
        lock (Gate)
        {
            if (!_canStartAgain || _stamp is not { } expected || !IsCurrentGeneration()) return false;
            try
            {
                using var source = OpenCheckpoint(file, forRename: true);
                if (source is null || ReadSnapshot(source, file)?.Stamp != expected) return false;

                // Check both entries with non-following, exclusive opens. The source stays open through its rename.
                string archive = file + ".previous";
                bool replaceExisting;
                using (var existing = OpenCheckpoint(archive, forRename: true))
                {
                    replaceExisting = existing is not null;
                    if (existing is not null && CheckedFacts(existing, archive) is null) return false;
                }
                if (!IsCurrentGeneration() || !NoFollow.Rename(source, _paths.Guard.CheckReal(archive), replaceExisting)) return false;

                _stamp = null;
                _knowledge = null;
                _canStartAgain = false;
                LoadFailed = false;
                return true;
            }
            catch (Exception error) when (FileOrJsonError(error)) { return false; }
        }
    }

    private bool PrepareGeneration(string file)
    {
        try
        {
            _generation = _readGeneration();
            if (_generation is not { } generation) return true;
            string receipt = file + ".generation";
            string expected = generation.ToString("N");
            using (var acknowledged = OpenCheckpoint(receipt))
            {
                if (acknowledged is not null)
                {
                    if (ReadSnapshot(acknowledged, receipt) is not { } snapshot) return false;
                    if (snapshot.Bytes.Length != 32) return false;
                    string recorded = Encoding.ASCII.GetString(snapshot.Bytes.Span);
                    if (!Guid.TryParseExact(recorded, "N", out var acknowledgedGeneration) ||
                        acknowledgedGeneration == Guid.Empty || recorded != acknowledgedGeneration.ToString("N"))
                        return false;
                    if (acknowledgedGeneration == generation) return true;
                }
            }

            string previous = file + ".previous";
            // Validate both exact entries before marking either for deletion. A sharing refusal or a link keeps
            // the old setup hidden until the next open can finish the reset.
            using (var active = OpenCheckpoint(file, forRename: true))
            using (var backup = OpenCheckpoint(previous, forRename: true))
            {
                if (active is not null && CheckedFacts(active, file) is null) return false;
                if (backup is not null && CheckedFacts(backup, previous) is null) return false;
                if (!IsCurrentGeneration()) return false;
                if (backup is not null && !NoFollow.DeleteOnClose(backup)) return false;
                if (active is not null && !NoFollow.DeleteOnClose(active)) return false;
            }
            if (!IsCurrentGeneration()) return false;
            // An interrupted write may have left this exact temporary receipt. Check its handle before
            // removing it, and create the new one exclusively so an unexpected entry is never overwritten.
            string temporaryReceipt = receipt + ".tmp";
            using (var temporary = OpenCheckpoint(temporaryReceipt, forRename: true))
            {
                if (temporary is not null && (CheckedFacts(temporary, temporaryReceipt) is null || !NoFollow.DeleteOnClose(temporary)))
                    return false;
            }
            DurableFile.Replace(_paths.Guard, receipt, expected,
                open: (path, _, access, share, append) => NoWaitOpen.Open(path, FileMode.CreateNew, access, share, append));
            _knowledge = null;
            return true;
        }
        catch (Exception error) when (FileOrJsonError(error)) { return false; }
    }

    private bool IsCurrentGeneration()
    {
        try { return _readGeneration() == _generation; }
        catch (Exception error) when (FileOrJsonError(error)) { return false; }
    }

    private StorageBaseline? ReadCheckpoint(StorageKnowledge? currentKnowledge, out bool failed, out CheckpointStamp? stamp)
    {
        failed = false;
        stamp = null;
        if (FilePath is not string file) return Refused(out failed);

        try
        {
            using var handle = OpenCheckpoint(file);
            if (handle is null) return null;
            if (ReadSnapshot(handle, file) is not { } snapshot) return Refused(out failed);
            stamp = snapshot.Stamp;

            using var document = JsonDocument.Parse(snapshot.Bytes, new JsonDocumentOptions { MaxDepth = MaxDepth });
            if (DuplicateFields(document.RootElement)) return Refused(out failed);

            var checkpoint = document.RootElement.Deserialize<Checkpoint>(JsonOptions);
            if (checkpoint is not { Version: Version, Baseline: { } state }) return Refused(out failed);
            if (state.Inventory is not null || state.Environment is not null)
            {
                var knowledge = currentKnowledge ?? _knowledge ?? _catalogue(new StorageDiscoveryBudget(default))?.Knowledge;
                state = state with
                {
                    Inventory = state.Inventory is { } inventory ? inventory with { Knowledge = knowledge } : null,
                    Environment = state.Environment is { } environment ? environment with { Knowledge = knowledge } : null
                };
                if (!StorageReview.IsValid(state)) return Refused(out failed);
                _knowledge = knowledge;
                return state;
            }
            return StorageReview.IsValid(state) ? state : Refused(out failed);
        }
        catch (Exception error) when (FileOrJsonError(error))
        {
            return Refused(out failed);
        }
    }

    private static NoFollow.Facts? CheckedFacts(SafeFileHandle handle, string file)
    {
        if (!LinkNative.OnDisk(handle) || !NoFollow.SamePath(NoFollow.FinalPath(handle), file)) return null;
        var facts = NoFollow.Query(handle);
        return CanReadCheckpoint(facts) ? facts : null;
    }

    internal static bool CanReadCheckpoint(NoFollow.Facts facts)
    {
        const FileAttributes unsafeAttributes = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline;
        return (facts.Attributes & unsafeAttributes) == 0 && facts.Links == 1 && facts.Length is >= 0 and <= MaxBytes;
    }

    private static (ReadOnlyMemory<byte> Bytes, CheckpointStamp Stamp)? ReadSnapshot(SafeFileHandle handle, string file)
    {
        if (CheckedFacts(handle, file) is not { } facts) return null;
        // Read through the checked handle. An extra byte detects growth past the size we checked.
        var bytes = new byte[(int)facts.Length + 1];
        int used = 0;
        while (used < bytes.Length)
        {
            int count = RandomAccess.Read(handle, bytes.AsSpan(used), used);
            if (count == 0) break;
            used += count;
        }
        return used == facts.Length ? (bytes.AsMemory(0, used), Stamp(facts.Id, bytes.AsSpan(0, used))) : null;
    }

    private static CheckpointStamp Stamp(NoFollow.FileId id, ReadOnlySpan<byte> bytes) =>
        new(id, Convert.ToHexString(SHA256.HashData(bytes)));

    private SafeFileHandle? OpenCheckpoint(string file, bool forRename = false)
    {
        string path = _paths.Guard.CheckReal(file);
        try { return forRename ? NoWaitOpen.OpenForReadAndRenameNoFollow(path) : NoWaitOpen.OpenToReadNoFollow(path); }
        catch (FileNotFoundException) { return null; }
    }

    private static StorageBaseline? Refused(out bool failed)
    {
        failed = true;
        return null;
    }

    private static bool DuplicateFields(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Any(DuplicateFields);
        if (element.ValueKind != JsonValueKind.Object) return false;

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name) || DuplicateFields(property.Value)) return true;
        }
        return false;
    }

    private static bool FileOrJsonError(Exception error) =>
        error is IOException or UnauthorizedAccessException or Win32Exception or JsonException or
            InvalidOperationException or ArgumentException or NotSupportedException or System.Security.SecurityException;
}
