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
    bool LoadFailed => false;
    StorageBaseline Load();
    bool Save(StorageBaseline state);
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

    private readonly AppPaths _paths;
    private readonly Func<StorageDiscoveryBudget, StorageInstallationCatalogue?> _catalogue;
    private StorageKnowledge? _knowledge;
    internal string? FilePath { get; }
    public bool LoadFailed { get; private set; }

    public StorageStore(AppPaths paths, StorageInstallationCatalogue? initialCatalogue)
        : this(paths, Interop.CurrentUser()?.Value, _ => initialCatalogue) { }

    // Tests supply a fictional account identity. The original identity is never written to disk.
    internal StorageStore(AppPaths paths, string? account, Func<StorageDiscoveryBudget, StorageInstallationCatalogue?>? catalogue = null)
    {
        _paths = paths;
        _catalogue = catalogue ?? (budget => StorageCatalogueUpdates.LoadActive(paths, budget));
        if (account is not { Length: > 0 and <= 256 }) return;

        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes("PoolWatch Storage Watch account\n" + account));
        FilePath = Path.Combine(paths.DataRoot, "storage-baseline-" + Convert.ToHexString(key) + ".json");
    }

    public StorageBaseline Load()
    {
        lock (Gate)
        {
            var state = ReadCheckpoint(null, out bool failed);
            LoadFailed = failed;
            return state ?? new StorageBaseline();
        }
    }

    public bool Save(StorageBaseline state)
    {
        if (FilePath is not string file || state is null || !StorageReview.IsValid(state)) return false;

        lock (Gate)
        {
            // A failed load returned a blank flow. Preserve the previous checkpoint until a fresh load succeeds.
            if (LoadFailed) return false;
            var currentKnowledge = state.Inventory?.Knowledge ?? state.Environment?.Knowledge;
            var previous = ReadCheckpoint(currentKnowledge, out bool readFailed);
            if (readFailed) return false;

            // A delayed save from a second window must not undo a completed baseline.
            if (previous is { Step: StorageStep.Confirmed } saved)
                return state.Step == StorageStep.Confirmed && state.ConfirmedUtc == saved.ConfirmedUtc &&
                    state.RequestFingerprint == saved.RequestFingerprint && state.Findings.SequenceEqual(saved.Findings);

            string? created = null;
            try
            {
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(new Checkpoint(Version, state), JsonOptions);
                if (json.Length > MaxBytes) return false;

                _paths.Guard.CheckReal(file);
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = NoWaitOpen.Open(_paths.Guard.CheckReal(temporary), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = temporary;
                    stream.Write(json);
                    stream.Flush(flushToDisk: true);
                }
                NoWaitOpen.FailIfOpenWouldWait(_paths.Guard.CheckReal(file));
                File.Move(_paths.Guard.CheckReal(temporary), _paths.Guard.CheckReal(file), overwrite: true);
                created = null;
                _knowledge = currentKnowledge ?? _knowledge;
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

    private StorageBaseline? ReadCheckpoint(StorageKnowledge? currentKnowledge, out bool failed)
    {
        failed = false;
        if (FilePath is not string file) return Refused(out failed);

        try
        {
            using var handle = OpenCheckpoint(file);
            if (handle is null) return null;
            if (!LinkNative.OnDisk(handle) || !NoFollow.SamePath(NoFollow.FinalPath(handle), file))
                return Refused(out failed);

            var facts = NoFollow.Query(handle);
            if ((facts.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                facts.Links != 1 || facts.Length is <= 0 or > MaxBytes)
                return Refused(out failed);

            // Read through the checked handle. An extra byte detects growth past the size we checked.
            var bytes = new byte[(int)facts.Length + 1];
            int used = 0;
            while (used < bytes.Length)
            {
                int count = RandomAccess.Read(handle, bytes.AsSpan(used), used);
                if (count == 0) break;
                used += count;
            }
            if (used != facts.Length) return Refused(out failed);

            using var document = JsonDocument.Parse(bytes.AsMemory(0, used), new JsonDocumentOptions { MaxDepth = MaxDepth });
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

    private SafeFileHandle? OpenCheckpoint(string file)
    {
        string path = _paths.Guard.CheckReal(file);
        try { return NoWaitOpen.OpenToReadNoFollow(path); }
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
            InvalidOperationException or ArgumentException or NotSupportedException;
}
