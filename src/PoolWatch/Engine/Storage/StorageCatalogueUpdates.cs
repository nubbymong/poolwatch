using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage;

internal enum StorageCatalogueUpdateOutcome { Installed, Current, Unavailable }

internal sealed record StorageCatalogueUpdateResult(StorageCatalogueUpdateOutcome Outcome, string? Revision);

internal interface IStorageCatalogueUpdates
{
    Task<StorageCatalogueUpdateResult> CheckAsync(CancellationToken stop);
}

/// <summary>Checks the public approval for one Storage Watch catalogue, only at the user's request.</summary>
internal sealed class StorageCatalogueUpdates : IStorageCatalogueUpdates
{
    private const string Repository = "https://api.github.com/repositories/" + UpdateCheck.RepositoryId;
    private const string Directory = Repository + "/contents/knowledge/storage/";
    private const string Pack = Directory + "installation-catalogue.json";
    private const string Raw = "application/vnd.github.raw+json";
    private const string Json = "application/vnd.github+json";
    private const int OwnerId = 192402368;
    private const int MaxPointerBytes = 256;
    private const int MaxCommitBytes = 64 * 1024;
    private const string ApprovalPrefix = "Approve AI Dev Companion storage knowledge ";
    private const string SignatureStart = "-----BEGIN PGP SIGNATURE-----\n";
    private const string SignatureEnd = "\n-----END PGP SIGNATURE-----";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false, MaxDepth = 24 };

    internal const string CacheName = "storage-knowledge.pack";
    private const int DigestSize = SHA256.HashSizeInBytes;
    private static ReadOnlySpan<byte> CacheTag => "PWK1"u8;
    private static int PackDigestOffset => CacheTag.Length + 2 * sizeof(int);
    private static int HeaderDigestOffset => PackDigestOffset + DigestSize;
    private static int CacheHeaderSize => HeaderDigestOffset + DigestSize;
    private static readonly object CacheGate = new();

    private readonly record struct CacheRead(StorageInstallationCatalogue? Catalogue, (int DateNumber, int Sequence)? Floor,
        bool Missing = false)
    {
        public bool Blocked => !Missing && Floor is null;
    }

    private readonly AppPaths _paths;
    private readonly Func<HttpMessageHandler> _newHandler;
    private readonly Func<SafeFileHandle, bool> _protectedEntry;
    private string CachePath => Path.Combine(_paths.DataRoot, CacheName);

    public StorageCatalogueUpdates(AppPaths paths)
        : this(paths, UpdateCheck.NewHandler, entry => InstallGuard.WhoMayChange(NoFollow.Security(entry), filesInIt: true) is null) { }

    internal StorageCatalogueUpdates(AppPaths paths, Func<HttpMessageHandler> newHandler, Func<SafeFileHandle, bool> protectedEntry) =>
        (_paths, _newHandler, _protectedEntry) = (paths, newHandler, protectedEntry);

    public static StorageInstallationCatalogue? LoadActive(AppPaths paths, StorageDiscoveryBudget budget) =>
        new StorageCatalogueUpdates(paths).Current(budget);

    public StorageInstallationCatalogue? Current(StorageDiscoveryBudget budget)
    {
        var deployed = StorageInstallationCatalogue.LoadDeployed(budget);
        return Active(deployed, ReadCache(budget).Catalogue);
    }

    public async Task<StorageCatalogueUpdateResult> CheckAsync(CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(Timeout);
        var budget = new StorageDiscoveryBudget(deadline.Token);
        string? revision = null;
        try
        {
            var deployed = StorageInstallationCatalogue.LoadDeployed(budget);
            var known = ReadCache(budget);
            revision = Active(deployed, known.Catalogue)?.Revision;
            if (revision is null || known.Blocked) return new(StorageCatalogueUpdateOutcome.Unavailable, revision);

            budget.Check();
            // This handler never follows redirects or uses cookies or credentials. The invoker leaves the body unread.
            using var http = new HttpMessageInvoker(_newHandler(), disposeHandler: true);
            var pointer = await GetAsync(http, Directory + "approved.json?ref=main", Raw, MaxPointerBytes, budget.Token).ConfigureAwait(false);
            if (pointer.Status == HttpStatusCode.NotFound) return new(StorageCatalogueUpdateOutcome.Current, revision);
            if (pointer.Body is not { } index || ApprovedCommit(index) is not { } sha)
                return new(StorageCatalogueUpdateOutcome.Unavailable, revision);

            var approval = await GetAsync(http, Repository + "/commits?sha=" + sha + "&per_page=1", Json, MaxCommitBytes, budget.Token)
                .ConfigureAwait(false);
            if (approval.Body is not { } commit || ApprovedDigest(commit, sha) is not { } digest)
                return new(StorageCatalogueUpdateOutcome.Unavailable, revision);

            var answer = await GetAsync(http, Pack + "?ref=" + sha, Raw, StorageInstallationCatalogue.MaxBytes, budget.Token)
                .ConfigureAwait(false);
            if (answer.Body is not { } bytes || !SHA256.HashData(bytes).AsSpan().SequenceEqual(digest) ||
                StorageInstallationCatalogue.Parse(bytes) is not { } candidate)
                return new(StorageCatalogueUpdateOutcome.Unavailable, revision);

            return Promote(deployed, candidate, digest, bytes, budget);
        }
        catch (Exception error) when (ReadFailed(error) || error is HttpRequestException or OperationCanceledException)
        {
            return new(StorageCatalogueUpdateOutcome.Unavailable, revision);
        }
    }

    private static async Task<(HttpStatusCode Status, byte[]? Body)> GetAsync(HttpMessageInvoker http, string url, string accept,
        int limit, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("AI-Dev-Companion", "1"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        using var response = await http.SendAsync(request, stop).ConfigureAwait(false);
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

    private static byte[]? ApprovedDigest(byte[] bytes, string sha)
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
        if (message is null || !message.StartsWith(ApprovalPrefix, StringComparison.Ordinal) ||
            message.Length != ApprovalPrefix.Length + 64) return null;
        ReadOnlySpan<char> hash = message.AsSpan(ApprovalPrefix.Length);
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

    private static string? Text(JsonElement entry, string name) =>
        Field(entry, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool IsOwner(JsonElement gitHubAccount) =>
        Field(gitHubAccount, "id") is { ValueKind: JsonValueKind.Number } id && id.TryGetInt32(out int number) && number == OwnerId;

    private static bool LowerHex(ReadOnlySpan<char> hex)
    {
        foreach (char c in hex)
            if (!char.IsAsciiDigit(c) && c is not (>= 'a' and <= 'f')) return false;
        return true;
    }

    private static StorageInstallationCatalogue? Active(StorageInstallationCatalogue? deployed, StorageInstallationCatalogue? cached) =>
        cached is not null && (deployed is null || deployed.IsCompatibleSuccessor(cached)) ? cached : deployed;

    private StorageCatalogueUpdateResult Promote(StorageInstallationCatalogue? deployed, StorageInstallationCatalogue candidate,
        byte[] digest, byte[] bytes, StorageDiscoveryBudget budget)
    {
        // The tray is the only writer. Recheck after the network work so a slower check cannot undo a newer one.
        lock (CacheGate)
        {
            var known = ReadCache(budget);
            var active = Active(deployed, known.Catalogue);
            if (known.Blocked || active is null) return new(StorageCatalogueUpdateOutcome.Unavailable, active?.Revision);
            int comparison = candidate.Version.CompareTo(active.Version);
            int floorComparison = known.Floor is { } floor ? candidate.Version.CompareTo(floor) : 1;
            if (comparison == 0 && floorComparison >= 0) return new(StorageCatalogueUpdateOutcome.Current, active.Revision);
            if (comparison <= 0 || floorComparison <= 0 || (deployed is not null && !deployed.IsCompatibleSuccessor(candidate)) ||
                (known.Catalogue is { } cached && !cached.IsCompatibleSuccessor(candidate)))
                return new(StorageCatalogueUpdateOutcome.Unavailable, active.Revision);

            return SaveCache(candidate.Version, digest, bytes, replace: !known.Missing, budget)
                ? new(StorageCatalogueUpdateOutcome.Installed, candidate.Revision)
                : new(StorageCatalogueUpdateOutcome.Unavailable, active.Revision);
        }
    }

    private CacheRead ReadCache(StorageDiscoveryBudget budget)
    {
        try
        {
            budget.Check();
            if (!RootProtected()) return default;
            string file = _paths.Guard.CheckReal(CachePath);

            SafeFileHandle handle;
            try { handle = NoWaitOpen.OpenToReadNoFollow(file); }
            catch (FileNotFoundException) { return new(null, null, Missing: true); }

            using (handle)
            {
                if (!LinkNative.OnDisk(handle) || !NoFollow.SamePath(NoFollow.FinalPath(handle), file)) return default;
                var facts = NoFollow.Query(handle);
                if ((facts.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                    facts.Links != 1 || !_protectedEntry(handle)) return default;

                return ReadCacheData(handle, facts.Length, budget);
            }
        }
        catch (Exception error) when (ReadFailed(error)) { return default; }
    }

    private static CacheRead ReadCacheData(SafeFileHandle handle, long fileLength, StorageDiscoveryBudget budget)
    {
        Span<byte> header = stackalloc byte[CacheHeaderSize];
        int headerRead = ReadBytes(handle, header, 0, budget);
        if (headerRead != Math.Min(fileLength, CacheHeaderSize) || headerRead < DigestSize) return default;

        // The protected header keeps the last accepted revision even when the bounded body cannot be used.
        CacheRead recovery = default;
        int bodyOffset = DigestSize;
        ReadOnlySpan<byte> digest = header[..DigestSize];
        if (header.StartsWith(CacheTag))
        {
            if (headerRead != CacheHeaderSize ||
                !SHA256.HashData(header[..HeaderDigestOffset]).AsSpan().SequenceEqual(header[HeaderDigestOffset..]))
                return default;

            int date = BinaryPrimitives.ReadInt32LittleEndian(header[CacheTag.Length..]);
            int sequence = BinaryPrimitives.ReadInt32LittleEndian(header[(CacheTag.Length + sizeof(int))..]);
            if (date < 0 || date > DateOnly.MaxValue.DayNumber || sequence <= 0) return default;

            recovery = new(null, (date, sequence));
            bodyOffset = CacheHeaderSize;
            digest = header.Slice(PackDigestOffset, DigestSize);
        }

        long bodyLength = fileLength - bodyOffset;
        if (bodyLength is <= 0 or > StorageInstallationCatalogue.MaxBytes) return recovery;
        byte[] body = new byte[(int)bodyLength + 1];
        int used = ReadBytes(handle, body, bodyOffset, budget);
        if (used != bodyLength || !SHA256.HashData(body.AsSpan(0, used)).AsSpan().SequenceEqual(digest)) return recovery;

        byte[] bytes = body[..used];
        var catalogue = StorageInstallationCatalogue.Parse(bytes);
        if (recovery.Floor is { } accepted) return catalogue?.Version == accepted ? new(catalogue, accepted) : recovery;
        if (catalogue is not null) return new(catalogue, catalogue.Version);

        // Older frames contain only a digest and JSON. A checked revision still protects a cache the current parser rejects.
        using var legacy = JsonDocument.Parse(bytes, StrictJson);
        return StorageInstallationCatalogue.TryVersion(Text(legacy.RootElement, "revision"), out var floor)
            ? new(null, floor) : default;
    }

    private static int ReadBytes(SafeFileHandle handle, Span<byte> buffer, int offset, StorageDiscoveryBudget budget)
    {
        int used = 0;
        while (used < buffer.Length)
        {
            budget.Check();
            int count = RandomAccess.Read(handle, buffer[used..], offset + used);
            if (count == 0) break;
            used += count;
        }
        return used;
    }

    private bool RootProtected()
    {
        string root = _paths.Guard.CheckReal(_paths.DataRoot);
        using var handle = NoFollow.Open(root, dir: true, NoFollow.ReadAccess, NoFollow.ShareAll);
        return !handle.IsInvalid && LinkNative.OnDisk(handle) && NoFollow.SamePath(NoFollow.FinalPath(handle), root) &&
            (NoFollow.Query(handle).Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory &&
            _protectedEntry(handle);
    }

    private bool SaveCache((int DateNumber, int Sequence) version, byte[] digest, byte[] bytes, bool replace,
        StorageDiscoveryBudget budget)
    {
        string? created = null;
        try
        {
            string file = _paths.Guard.CheckReal(CachePath);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            budget.Check();
            using (var stream = NoWaitOpen.Open(_paths.Guard.CheckReal(temporary), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = temporary;
                if (!_protectedEntry(stream.SafeFileHandle)) return false;
                Span<byte> header = stackalloc byte[CacheHeaderSize];
                CacheTag.CopyTo(header);
                BinaryPrimitives.WriteInt32LittleEndian(header[CacheTag.Length..], version.DateNumber);
                BinaryPrimitives.WriteInt32LittleEndian(header[(CacheTag.Length + sizeof(int))..], version.Sequence);
                digest.AsSpan().CopyTo(header[PackDigestOffset..HeaderDigestOffset]);
                SHA256.HashData(header[..HeaderDigestOffset], header[HeaderDigestOffset..]);
                stream.Write(header);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            budget.Check();
            NoWaitOpen.FailIfOpenWouldWait(_paths.Guard.CheckReal(file));
            File.Move(_paths.Guard.CheckReal(temporary), _paths.Guard.CheckReal(file), overwrite: replace);
            created = null;
            return true;
        }
        catch (Exception error) when (ReadFailed(error) || error is OperationCanceledException) { return false; }
        finally
        {
            if (created is not null)
            {
                try { File.Delete(_paths.Guard.CheckReal(created)); }
                catch (Exception error) when (ReadFailed(error)) { }
            }
        }
    }

    private static bool ReadFailed(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or JsonException or
            InvalidOperationException or ArgumentException or NotSupportedException;
}
