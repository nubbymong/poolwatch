using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Knowledge;
using PoolWatch.Engine.Storage;
using PoolWatch.Native;

namespace PoolWatch.Engine;

internal enum KnowledgeKind { Storage, Memory }
internal enum KnowledgeOutcome { Installed, Current, Unavailable, Cancelled }
internal sealed record KnowledgeStatus(string? Revision, DateTimeOffset? LastSuccessfulCheckUtc, KnowledgeOutcome? Outcome);

internal interface IKnowledgeUpdates
{
    Task<KnowledgeStatus> CheckAsync(KnowledgeKind kind, CancellationToken stop);
    KnowledgeStatus ReadStatus(KnowledgeKind kind);
}

/// <summary>Acquires data only. The caller controls scheduling and whether an update check may run.</summary>
internal sealed class KnowledgeUpdates : IKnowledgeUpdates
{
    internal const string MemoryCacheName = "memory-knowledge.pack";
    internal const string MemoryStatusName = "memory-knowledge.status";
    internal const string StorageStatusName = "storage-knowledge.status";
    private static readonly object MemoryCacheGate = new();
    private static ReadOnlySpan<byte> MemoryTag => "PWM1"u8;
    private static readonly (int DateNumber, int Sequence) BundledVersion = VersionOf(KnowledgeBase.BundledRevision);

    private readonly StorageCatalogueUpdates _storage;
    private readonly Func<HttpMessageHandler> _newHandler;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly KnowledgeFiles _files;
    private readonly ChannelState _storageState;
    private readonly ChannelState _memoryState;
    private readonly Lazy<KnowledgeBase> _openingMemory;
    private KnowledgeBase? _acceptedMemory;

    private sealed class ChannelState(KnowledgeFiles files, string file)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Lazy<DateTimeOffset?> Saved = new(() => files.Read<DateTimeOffset?>(file, ReadStamp, null));
        public volatile KnowledgeStatus? Last;
        public readonly string File = file;
    }

    public KnowledgeUpdates(AppPaths paths)
        : this(paths, UpdateCheck.NewHandler, KnowledgeFiles.IsProtected, () => DateTimeOffset.UtcNow) { }

    internal KnowledgeUpdates(AppPaths paths, Func<HttpMessageHandler> newHandler,
        Func<SafeFileHandle, bool> protectedEntry, Func<DateTimeOffset> utcNow)
    {
        _storage = new(paths, newHandler, protectedEntry);
        _newHandler = newHandler;
        _utcNow = utcNow;
        _files = new(paths, protectedEntry);
        _storageState = new(_files, StorageStatusName);
        _memoryState = new(_files, MemoryStatusName);
        _openingMemory = new(() => ActiveMemory(ReadMemoryCache(default)).Knowledge);
    }

    /// <summary>The immutable pack for one operation. It opens the verified local copy once, then reads from memory.</summary>
    public KnowledgeBase MemoryKnowledge() => Volatile.Read(ref _acceptedMemory) ?? _openingMemory.Value;

    public KnowledgeStatus ReadStatus(KnowledgeKind kind)
    {
        var state = State(kind);
        var last = state.Last;
        string? revision = kind == KnowledgeKind.Storage
            ? _storage.Current(new StorageDiscoveryBudget(default))?.Revision : MemoryKnowledge().Revision;
        return new(revision, last?.LastSuccessfulCheckUtc ?? state.Saved.Value, last?.Outcome);
    }

    public async Task<KnowledgeStatus> CheckAsync(KnowledgeKind kind, CancellationToken stop)
    {
        var state = State(kind);
        try { await state.Gate.WaitAsync(stop).ConfigureAwait(false); }
        catch (OperationCanceledException) { return ReadStatus(kind) with { Outcome = KnowledgeOutcome.Cancelled }; }

        try
        {
            var (outcome, revision) = kind == KnowledgeKind.Storage
                ? ToKnowledgeResult(await _storage.CheckAsync(stop).ConfigureAwait(false))
                : await CheckMemoryAsync(stop).ConfigureAwait(false);
            if (outcome == KnowledgeOutcome.Unavailable && stop.IsCancellationRequested)
                outcome = KnowledgeOutcome.Cancelled;

            var before = state.Last?.LastSuccessfulCheckUtc ?? state.Saved.Value;
            if (outcome is KnowledgeOutcome.Installed or KnowledgeOutcome.Current)
            {
                before = _utcNow().ToUniversalTime();
                byte[] stamp = new byte[sizeof(long)];
                BinaryPrimitives.WriteInt64LittleEndian(stamp, before.Value.UtcTicks);
                // This date is advisory. A refused status write must not undo an accepted pack.
                _files.Save(state.File, [], stamp, replace: true, default);
            }
            var result = new KnowledgeStatus(revision ?? ReadStatus(kind).Revision, before, outcome);
            state.Last = result;
            return result;
        }
        finally { state.Gate.Release(); }
    }

    private async Task<(KnowledgeOutcome Outcome, string? Revision)> CheckMemoryAsync(CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(KnowledgeApproval.Timeout);
        var token = deadline.Token;
        try
        {
            var current = ReadMemoryCache(token);
            if (current.Blocked) return (KnowledgeOutcome.Unavailable, MemoryKnowledge().Revision);

            using var http = new HttpMessageInvoker(_newHandler(), disposeHandler: true);
            var response = await KnowledgeApproval.FetchAsync(http, KnowledgeKind.Memory, KnowledgeBase.MaxSnapshotBytes, token)
                .ConfigureAwait(false);
            if (response.NoApproval) return (KnowledgeOutcome.Current, MemoryKnowledge().Revision);
            if (response.Bytes is not { } bytes || response.Digest is not { } digest ||
                KnowledgeBase.ParseSnapshot(bytes) is not { } candidate)
                return (KnowledgeOutcome.Unavailable, MemoryKnowledge().Revision);

            return PromoteMemory(candidate, digest, bytes, token);
        }
        catch (Exception error) when (KnowledgeFiles.ReadFailed(error) || error is HttpRequestException or OperationCanceledException)
        {
            return (KnowledgeOutcome.Unavailable, MemoryKnowledge().Revision);
        }
    }

    private (KnowledgeOutcome Outcome, string? Revision) PromoteMemory(KnowledgeBase candidate, byte[] digest, byte[] bytes, CancellationToken stop)
    {
        lock (MemoryCacheGate)
        {
            var known = ReadMemoryCache(stop);
            var (active, version) = ActiveMemory(known);
            if (known.Blocked) return (KnowledgeOutcome.Unavailable, active.Revision);
            var candidateVersion = VersionOf(candidate.Revision);
            int compare = candidateVersion.CompareTo(version);
            int compareFloor = known.Floor is { } floor ? candidateVersion.CompareTo(floor) : 1;
            if (compare == 0 && compareFloor == 0 && known.Digest is { } accepted && digest.AsSpan().SequenceEqual(accepted))
                return (KnowledgeOutcome.Current, active.Revision);
            if (compare <= 0 || compareFloor <= 0 ||
                !_files.Save(MemoryCacheName, KnowledgePackFrame.Header(MemoryTag, candidateVersion, digest), bytes, !known.Missing, stop))
                return (KnowledgeOutcome.Unavailable, active.Revision);
            Volatile.Write(ref _acceptedMemory, candidate);
            return (KnowledgeOutcome.Installed, candidate.Revision);
        }
    }

    private readonly record struct MemoryCache(KnowledgeBase? Knowledge, (int DateNumber, int Sequence)? Floor, byte[]? Digest = null, bool Missing = false)
    {
        public bool Blocked => !Missing && Floor is null;
    }

    private MemoryCache ReadMemoryCache(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        return _files.Read(MemoryCacheName, (handle, length) =>
        {
            var (body, floor) = KnowledgePackFrame.Read(handle, length, MemoryTag, KnowledgeBase.MaxSnapshotBytes, allowLegacy: false, stop: stop);
            if (body is not null && KnowledgeBase.ParseSnapshot(body) is { } knowledge && VersionOf(knowledge.Revision) == floor)
                return new MemoryCache(knowledge, floor, SHA256.HashData(body));
            return new MemoryCache(null, floor);
        }, new MemoryCache(null, null, Missing: true));
    }

    private static (KnowledgeBase Knowledge, (int DateNumber, int Sequence) Version) ActiveMemory(MemoryCache cache) =>
        cache is { Knowledge: { } knowledge, Floor: { } floor } && floor.CompareTo(BundledVersion) > 0
            ? (knowledge, floor) : (KnowledgeBase.Embedded(), BundledVersion);

    private static (int DateNumber, int Sequence) VersionOf(string? text)
    {
        if (!KnowledgeBase.TryRevision(text, out var version)) throw new ArgumentException("Expected a validated knowledge revision.", nameof(text));
        return version;
    }

    private ChannelState State(KnowledgeKind kind) => kind switch
    {
        KnowledgeKind.Storage => _storageState,
        KnowledgeKind.Memory => _memoryState,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static (KnowledgeOutcome, string?) ToKnowledgeResult(StorageCatalogueUpdateResult result) => (result.Outcome switch
    {
        StorageCatalogueUpdateOutcome.Installed => KnowledgeOutcome.Installed,
        StorageCatalogueUpdateOutcome.Current => KnowledgeOutcome.Current,
        _ => KnowledgeOutcome.Unavailable,
    }, result.Revision);

    private static DateTimeOffset? ReadStamp(SafeFileHandle handle, long length)
    {
        Span<byte> stamp = stackalloc byte[sizeof(long) + 1];
        if (length != sizeof(long) || KnowledgeFiles.ReadBytes(handle, stamp, 0, default) != sizeof(long)) return null;
        long ticks = BinaryPrimitives.ReadInt64LittleEndian(stamp);
        return ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    }
}

/// <summary>Shared protected file operations for both knowledge channels. A refusal leaves the previous file in place.</summary>
internal sealed class KnowledgeFiles(AppPaths paths, Func<SafeFileHandle, bool> protectedEntry)
{
    public static bool IsProtected(SafeFileHandle entry) => InstallGuard.WhoMayChange(NoFollow.Security(entry), filesInIt: true) is null;

    public T Read<T>(string name, Func<SafeFileHandle, long, T> read, T missing)
    {
        try
        {
            if (!RootProtected()) return default!;
            string file = Guarded(name);
            SafeFileHandle handle;
            try { handle = NoWaitOpen.OpenToReadNoFollow(file); }
            catch (FileNotFoundException) { return missing; }

            using (handle)
            {
                if (!LinkNative.OnDisk(handle) || !NoFollow.SamePath(NoFollow.FinalPath(handle), file)) return default!;
                var facts = NoFollow.Query(handle);
                if ((facts.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                    facts.Links != 1 || !protectedEntry(handle)) return default!;
                return read(handle, facts.Length);
            }
        }
        catch (Exception error) when (ReadFailed(error)) { return default!; }
    }

    public bool Save(string name, ReadOnlySpan<byte> header, byte[] body, bool replace, CancellationToken stop)
    {
        string? created = null;
        try
        {
            stop.ThrowIfCancellationRequested();
            if (!RootProtected()) return false;
            string temporary = name + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = NoWaitOpen.Open(Guarded(temporary), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = temporary;
                if (!protectedEntry(stream.SafeFileHandle)) return false;
                stream.Write(header);
                stream.Write(body);
                stream.Flush(flushToDisk: true);
            }
            if (!RootProtected()) return false;
            NoWaitOpen.FailIfOpenWouldWait(Guarded(name));
            stop.ThrowIfCancellationRequested();
            File.Move(Guarded(temporary), Guarded(name), overwrite: replace);
            created = null;
            return true;
        }
        catch (Exception error) when (ReadFailed(error) || error is OperationCanceledException) { return false; }
        finally
        {
            if (created is not null)
            {
                try { File.Delete(Guarded(created)); }
                catch (Exception error) when (ReadFailed(error)) { }
            }
        }
    }

    private string Guarded(string name) => paths.Guard.CheckReal(Path.Combine(paths.DataRoot, name));

    private bool RootProtected()
    {
        string root = paths.Guard.CheckReal(paths.DataRoot);
        using var handle = NoFollow.Open(root, dir: true, NoFollow.ReadAccess, NoFollow.ShareAll);
        return !handle.IsInvalid && LinkNative.OnDisk(handle) && NoFollow.SamePath(NoFollow.FinalPath(handle), root) &&
            (NoFollow.Query(handle).Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory &&
            protectedEntry(handle);
    }

    public static int ReadBytes(SafeFileHandle handle, Span<byte> buffer, int offset, CancellationToken stop)
    {
        int used = 0;
        while (used < buffer.Length)
        {
            stop.ThrowIfCancellationRequested();
            int count = RandomAccess.Read(handle, buffer[used..], offset + used);
            if (count == 0) break;
            used += count;
        }
        return used;
    }

    public static bool ReadFailed(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or JsonException or
            InvalidOperationException or ArgumentException or NotSupportedException;
}

internal static class KnowledgePackFrame
{
    private const int TagSize = 4;
    private const int DigestSize = SHA256.HashSizeInBytes;
    private const int PackDigestOffset = TagSize + 2 * sizeof(int);
    private const int HeaderDigestOffset = PackDigestOffset + DigestSize;
    private const int HeaderSize = HeaderDigestOffset + DigestSize;

    public static byte[] Header(ReadOnlySpan<byte> tag, (int DateNumber, int Sequence) version, ReadOnlySpan<byte> digest)
    {
        byte[] header = new byte[HeaderSize];
        tag.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(TagSize), version.DateNumber);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(TagSize + sizeof(int)), version.Sequence);
        digest.CopyTo(header.AsSpan(PackDigestOffset));
        SHA256.HashData(header.AsSpan(0, HeaderDigestOffset), header.AsSpan(HeaderDigestOffset));
        return header;
    }

    public static (byte[]? Body, (int DateNumber, int Sequence)? Floor) Read(SafeFileHandle handle, long length,
        ReadOnlySpan<byte> tag, int maxBody, bool allowLegacy, CancellationToken stop)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        int headerRead = KnowledgeFiles.ReadBytes(handle, header, 0, stop);
        if (headerRead != Math.Min(length, HeaderSize) || headerRead < DigestSize) return default;

        // A checked header protects the accepted revision even when the body is damaged or incompatible.
        (int DateNumber, int Sequence)? floor = null;
        int bodyOffset = DigestSize;
        ReadOnlySpan<byte> digest = header[..DigestSize];
        if (header.StartsWith(tag))
        {
            if (headerRead != HeaderSize ||
                !SHA256.HashData(header[..HeaderDigestOffset]).AsSpan().SequenceEqual(header[HeaderDigestOffset..]))
                return default;
            int date = BinaryPrimitives.ReadInt32LittleEndian(header[TagSize..]);
            int sequence = BinaryPrimitives.ReadInt32LittleEndian(header[(TagSize + sizeof(int))..]);
            if (date < 0 || date > DateOnly.MaxValue.DayNumber || sequence <= 0) return default;
            floor = (date, sequence);
            bodyOffset = HeaderSize;
            digest = header.Slice(PackDigestOffset, DigestSize);
        }
        else if (!allowLegacy) return default;

        long bodyLength = length - bodyOffset;
        if (bodyLength <= 0 || bodyLength > maxBody) return (null, floor);
        byte[] body = new byte[(int)bodyLength + 1];
        int used = KnowledgeFiles.ReadBytes(handle, body, bodyOffset, stop);
        if (used != bodyLength || !SHA256.HashData(body.AsSpan(0, used)).AsSpan().SequenceEqual(digest)) return (null, floor);
        return (body[..used], floor);
    }
}

/// <summary>Reads an approval and its exact data blob from fixed GitHub endpoints.</summary>
internal static class KnowledgeApproval
{
    private const string Repository = "https://api.github.com/repositories/" + UpdateCheck.RepositoryId;
    private const string StorageDirectory = Repository + "/contents/knowledge/storage/";
    private const string MemoryDirectory = Repository + "/contents/knowledge/memory/";
    private const string Raw = "application/vnd.github.raw+json";
    private const string Json = "application/vnd.github+json";
    private const int OwnerId = 192402368;
    private const int MaxPointerBytes = 256;
    private const int MaxCommitBytes = 64 * 1024;
    private const string SignatureStart = "-----BEGIN PGP SIGNATURE-----\n";
    private const string SignatureEnd = "\n-----END PGP SIGNATURE-----";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    internal static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false, MaxDepth = 24 };

    internal readonly record struct Reply(bool NoApproval, byte[]? Bytes, byte[]? Digest);

    public static async Task<Reply> FetchAsync(HttpMessageInvoker http, KnowledgeKind kind, int maxPackBytes,
        CancellationToken stop)
    {
        var (directory, pack, approvalPrefix) = kind switch
        {
            KnowledgeKind.Storage => (StorageDirectory, "installation-catalogue.json", "Approve AI Dev Companion storage knowledge "),
            KnowledgeKind.Memory => (MemoryDirectory, "snapshot.json", "Approve AI Dev Companion memory knowledge "),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var pointer = await GetAsync(http, directory + "approved.json?ref=main", Raw, MaxPointerBytes, stop).ConfigureAwait(false);
        if (pointer.Status == HttpStatusCode.NotFound) return new(NoApproval: true, null, null);
        if (pointer.Body is not { } index || ApprovedCommit(index) is not { } sha) return default;
        var approval = await GetAsync(http, Repository + "/commits?sha=" + sha + "&per_page=1", Json, MaxCommitBytes, stop).ConfigureAwait(false);
        if (approval.Body is not { } commit || ApprovedDigest(commit, sha, approvalPrefix) is not { } digest) return default;
        var answer = await GetAsync(http, directory + pack + "?ref=" + sha, Raw, maxPackBytes, stop).ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        return answer.Body is { } bytes && SHA256.HashData(bytes).AsSpan().SequenceEqual(digest)
            ? new(NoApproval: false, bytes, digest) : default;
    }

    private static async Task<(HttpStatusCode Status, byte[]? Body)> GetAsync(HttpMessageInvoker http, string url, string accept,
        int limit, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AI-Dev-Companion", "1"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        using var response = await http.SendAsync(request, stop).ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > limit)
            return (response.StatusCode, null);

        await using var stream = await response.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
        var buffer = new byte[limit + 1];
        int used = 0;
        while (used < buffer.Length)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(used), stop).ConfigureAwait(false);
            if (count == 0) break;
            used += count;
        }
        return (response.StatusCode, used is > 0 && used <= limit ? buffer[..used] : null);
    }

    private static string? ApprovedCommit(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, StrictJson);
        var pointer = document.RootElement;
        if (pointer.ValueKind != JsonValueKind.Object || pointer.EnumerateObject().Count() != 1) return null;
        string? sha = Text(pointer, "commit");
        return sha is { Length: 40 } && LowerHex(sha) ? sha : null;
    }

    private static byte[]? ApprovedDigest(byte[] bytes, string sha, string approvalPrefix)
    {
        // GitHub verifies the signature against the signing key it associates with the committer.
        // The SHA and both account IDs tie that verified metadata to this approval.
        using var document = JsonDocument.Parse(bytes, StrictJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 1) return null;
        var entry = root[0];
        if (Text(entry, "sha") != sha || !IsOwner(Field(entry, "author")) || !IsOwner(Field(entry, "committer"))) return null;

        var commit = Field(entry, "commit");
        string? message = Text(commit, "message");
        if (message is null || !message.StartsWith(approvalPrefix, StringComparison.Ordinal) ||
            message.Length != approvalPrefix.Length + 64) return null;
        ReadOnlySpan<char> hash = message.AsSpan(approvalPrefix.Length);
        if (!LowerHex(hash)) return null;

        var verification = Field(commit, "verification");
        if (Field(verification, "verified").ValueKind != JsonValueKind.True ||
            Text(verification, "reason") != "valid" ||
            Text(verification, "signature") is not { } signature || !Pgp(signature) ||
            Text(verification, "payload") is not { } payload || !SignedMessage(payload, message)) return null;
        return Convert.FromHexString(hash);
    }

    private static bool Pgp(string signature)
    {
        if (signature.EndsWith('\n')) signature = signature[..^1];
        return signature.Length > SignatureStart.Length + SignatureEnd.Length &&
            signature.StartsWith(SignatureStart, StringComparison.Ordinal) &&
            signature.EndsWith(SignatureEnd, StringComparison.Ordinal);
    }

    private static bool SignedMessage(string payload, string message)
    {
        int separator = payload.IndexOf("\n\n", StringComparison.Ordinal);
        if (!payload.StartsWith("tree ", StringComparison.Ordinal) || separator < 0) return false;
        ReadOnlySpan<char> signedText = payload.AsSpan(separator + 2);
        if (signedText.EndsWith("\n", StringComparison.Ordinal)) signedText = signedText[..^1];
        return signedText.SequenceEqual(message);
    }

    private static JsonElement Field(JsonElement entry, string name) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out var value) ? value : default;

    internal static string? Text(JsonElement entry, string name) =>
        Field(entry, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool IsOwner(JsonElement gitHubAccount) =>
        Field(gitHubAccount, "id") is { ValueKind: JsonValueKind.Number } id && id.TryGetInt32(out int number) && number == OwnerId;

    private static bool LowerHex(ReadOnlySpan<char> hex)
    {
        foreach (char c in hex)
            if (!char.IsAsciiDigit(c) && c is not (>= 'a' and <= 'f')) return false;
        return true;
    }
}
