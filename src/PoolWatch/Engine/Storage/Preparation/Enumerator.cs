using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Native;

namespace PoolWatch.Engine.Storage.Preparation;

internal sealed partial class Enumerator : IDirectorySource, IPreparationMetadataSource
{
    private readonly IDirectoryEnumerationNative native;
    private readonly TimeProvider time;

    public Enumerator() : this(new DirectoryEnumeration()) { }

    internal Enumerator(IDirectoryEnumerationNative native, TimeProvider? time = null)
    {
        this.native = native;
        this.time = time ?? TimeProvider.System;
    }

    public IDirectoryRoot OpenRoot(string approvedRoot) => new Root(native, time, ValidPath(approvedRoot) ? approvedRoot : null);

    private const int BufferSize = 64 * 1024, LargerBufferSize = 256 * 1024;
    private const int NoMoreFiles = 18, MoreData = 234, InvalidData = 13;
    private const int DirectoryAccess = 0x00100081; // SYNCHRONIZE | FILE_READ_ATTRIBUTES | FILE_LIST_DIRECTORY
    private const uint DirectoryShare = 1; // FILE_SHARE_READ, with no write or delete sharing
    private const uint OpenOptions = 0x00200021; // OPEN_REPARSE_POINT | SYNCHRONOUS_IO_NONALERT | DIRECTORY_FILE
    private const uint ObjectAttributes = 0x00001000; // OBJ_DONT_REPARSE

    private sealed partial class Root(IDirectoryEnumerationNative native, TimeProvider time, string? approvedRoot) : IDirectoryRoot
    {
        private string? volume;
        private int useFallback;

        public DirectoryReadResult ReadDirectory(string directory, EntryVisitor visit, BatchCheckpoint? checkpoint = null,
            CancellationToken cancellationToken = default)
            => ReadLimitedDirectory(directory, visit, checkpoint, cancellationToken, int.MaxValue);

        internal DirectoryReadResult ReadLimitedDirectory(string directory, EntryVisitor visit, BatchCheckpoint? checkpoint,
            CancellationToken cancellationToken, int entryLimit) =>
            ReadPinned(directory, (SafeFileHandle handle, ref Batch batch, ref bool fallback) =>
                ReadEntries(handle, visit, ref batch, ref fallback), checkpoint, cancellationToken, entryLimit);

        private delegate DirectoryReadResult PinnedReader(SafeFileHandle handle, ref Batch batch, ref bool fallback);

        private DirectoryReadResult ReadPinned(string directory, PinnedReader read, BatchCheckpoint? checkpoint,
            CancellationToken cancellationToken, int entryLimit = int.MaxValue)
        {
            if (approvedRoot is null || !ValidPath(directory) || !Within(directory, approvedRoot))
                return new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);

            var batch = new Batch(time, checkpoint, cancellationToken, entryLimit);
            var pins = new List<SafeFileHandle>();
            bool fallback = Volatile.Read(ref useFallback) != 0;
            try
            {
                if (cancellationToken.IsCancellationRequested || !batch.Flush()) return Stopped(fallback);
                string? fixedVolume = native.FixedVolume(directory[..2]);
                if (!batch.Check()) return Stopped(fallback);
                if (fixedVolume is null) return new(DirectoryReadState.Skipped, ReasonCode.Network, UsedFallback: fallback);
                string? original = Interlocked.CompareExchange(ref volume, fixedVolume, null);
                if (original is not null && !string.Equals(original, fixedVolume, StringComparison.OrdinalIgnoreCase))
                    return new(DirectoryReadState.Failed, ReasonCode.Vanished, UsedFallback: fallback);

                var outcome = Pin(fixedVolume + "\\", pins, ref batch);
                foreach (var component in directory.AsSpan(3).Split('\\'))
                {
                    if (outcome.State != DirectoryReadState.Complete) break;
                    var name = directory.AsSpan(3)[component];
                    if (!name.IsEmpty) outcome = Pin(name, pins, ref batch);
                }

                if (outcome.State == DirectoryReadState.Complete)
                    outcome = read(pins[^1], ref batch, ref fallback);
                if (outcome.State != DirectoryReadState.Stopped && !batch.Flush()) return Stopped(fallback);
                return outcome with { UsedFallback = fallback };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Stopped(fallback);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new(DirectoryReadState.Failed, ReasonCode.Unknown, UsedFallback: fallback, ExceptionType: ex.GetType().Name);
            }
            finally
            {
                for (int i = pins.Count - 1; i >= 0; i--) pins[i].Dispose();
            }
        }

        private DirectoryReadResult Pin(ReadOnlySpan<char> name, List<SafeFileHandle> pins, ref Batch batch)
        {
            if (!batch.Check()) return Stopped();
            var parent = pins.Count == 0 ? null : pins[^1];
            var handle = native.OpenDirectory(name, parent, DirectoryAccess, DirectoryShare, OpenOptions, ObjectAttributes, out int error);
            // Keep every checked ancestor pinned through both enumeration classes.
            pins.Add(handle);
            if (!batch.Check()) return Stopped();
            if (error != 0 || handle.IsInvalid) return Error(error);
            error = native.ReadAttributes(handle, out var attributes, out uint reparseTag);
            if (!batch.Check()) return Stopped();
            if (error != 0) return Error(error);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return new(DirectoryReadState.Skipped, ReasonCode.ReparsePoint, ReparseTag: reparseTag);
            if ((attributes & EntryRef.OfflineOrRecall) != 0)
                return new(DirectoryReadState.Skipped, ReasonCode.Offline);
            return (attributes & FileAttributes.Directory) != 0
                ? new(DirectoryReadState.Complete)
                : new(DirectoryReadState.Failed, ReasonCode.InvalidParameter);
        }

        private DirectoryReadResult ReadEntries(SafeFileHandle directory, EntryVisitor visit, ref Batch batch, ref bool fallback)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            int size = BufferSize;
            bool restart = true;
            try
            {
                while (batch.Check())
                {
                    DirectoryInformation info = fallback
                        ? (restart ? DirectoryInformation.FullRestart : DirectoryInformation.FullContinue)
                        : (restart ? DirectoryInformation.IdRestart : DirectoryInformation.IdContinue);
                    var bytes = buffer.AsSpan(0, size);
                    // The API has no returned byte count. Clear stale bytes before interpreting a partial reply.
                    bytes.Clear();
                    int error = native.ReadDirectory(directory, info, bytes);
                    if (!batch.Check()) return Stopped();
                    if (error == NoMoreFiles) return new(DirectoryReadState.Complete);
                    if (!fallback && restart && Unsupported(error))
                    {
                        fallback = true;
                        Volatile.Write(ref useFallback, 1);
                        continue;
                    }
                    if (error is not (0 or MoreData)) return Error(error);

                    var parsed = Parse(bytes, !fallback, visit, ref batch);
                    if (parsed == ParseResult.Stopped) return Stopped();
                    if (parsed == ParseResult.Complete)
                    {
                        restart = false;
                        continue;
                    }

                    // A restart can retry its first record without repeating any delivered entries.
                    if (error == MoreData && parsed == ParseResult.TruncatedFirst && restart && size == BufferSize)
                    {
                        byte[] larger = ArrayPool<byte>.Shared.Rent(LargerBufferSize);
                        ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                        buffer = larger;
                        size = LargerBufferSize;
                        continue;
                    }

                    return Error(error == MoreData ? MoreData : InvalidData);
                }
                return Stopped();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
    }

    private static bool Unsupported(int error) => error is 1 or 50 or 87 or 120 or 124;

    private enum ParseResult { Complete, TruncatedFirst, Invalid, Stopped }

    private static ParseResult Parse(ReadOnlySpan<byte> buffer, bool ids, EntryVisitor visit, ref Batch batch)
    {
        int header = ids ? 104 : 68;
        bool first = true;
        while (buffer.Length >= header)
        {
            int next = BinaryPrimitives.ReadInt32LittleEndian(buffer);
            int nameBytes = BinaryPrimitives.ReadInt32LittleEndian(buffer[60..]);
            if (nameBytes <= 0 || (nameBytes & 1) != 0) return ParseResult.Invalid;
            if (nameBytes > buffer.Length - header) return first ? ParseResult.TruncatedFirst : ParseResult.Invalid;
            if (next != 0 && ((next & 7) != 0 || next < header + nameBytes || next > buffer.Length))
                return ParseResult.Invalid;
            var name = MemoryMarshal.Cast<byte, char>(buffer.Slice(header, nameBytes));
            if (name.Contains('\0')) return ParseResult.Invalid;
            if (!name.SequenceEqual(".") && !name.SequenceEqual(".."))
            {
                if (!batch.Check()) return ParseResult.Stopped;
                visit(new EntryRef(name, (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(buffer[56..]),
                    BinaryPrimitives.ReadInt64LittleEndian(buffer[40..]), BinaryPrimitives.ReadInt64LittleEndian(buffer[48..]),
                    BinaryPrimitives.ReadInt64LittleEndian(buffer[24..]), ids ? BinaryPrimitives.ReadUInt64LittleEndian(buffer[96..]) : 0));
                batch.RecordEntry();
            }

            if (next == 0) return ParseResult.Complete;
            first = false;
            buffer = buffer[next..];
        }
        return ParseResult.Invalid;
    }

    private struct Batch(TimeProvider time, BatchCheckpoint? checkpoint, CancellationToken token, int entryLimit)
    {
        private long start = time.GetTimestamp();
        private int entries;
        private int remaining = entryLimit;

        internal void RecordEntry()
        {
            entries++;
            remaining--;
        }

        internal bool Check()
        {
            if (token.IsCancellationRequested) return entries > 0 && Flush();
            if (remaining == 0)
            {
                Flush();
                return false;
            }
            return entries < 256 && time.GetElapsedTime(start) < TimeSpan.FromMilliseconds(20) || Flush();
        }

        internal bool Flush()
        {
            bool next = checkpoint?.Invoke(entries) ?? true;
            entries = 0;
            start = time.GetTimestamp();
            return next && !token.IsCancellationRequested;
        }
    }

    private static DirectoryReadResult Stopped(bool fallback = false) => new(DirectoryReadState.Stopped, UsedFallback: fallback);

    private static DirectoryReadResult Error(int error)
    {
        ReasonCode reason = error switch
        {
            5 or 65 or 1314 => ReasonCode.Denied,
            2 or 3 or 15 or 1168 or 1617 => ReasonCode.Vanished,
            32 or 33 or 303 => ReasonCode.Locked,
            87 or 123 or 161 or 206 or 267 => ReasonCode.InvalidParameter,
            MoreData => ReasonCode.MoreData,
            51 or 53 or 64 or 67 or 1231 or 1232 => ReasonCode.Network,
            21 or 23 or 31 or 1117 or 1167 => ReasonCode.DeviceError,
            4350 => ReasonCode.Offline,
            1920 or 4395 => ReasonCode.ReparsePoint,
            _ => ReasonCode.Unknown
        };
        return new(reason is ReasonCode.Offline or ReasonCode.ReparsePoint ? DirectoryReadState.Skipped : DirectoryReadState.Failed,
            reason, error);
    }

    private static bool Within(string path, string root) => char.ToUpperInvariant(path[0]) == char.ToUpperInvariant(root[0]) &&
        path.AsSpan(2).StartsWith(root.AsSpan(2), StringComparison.Ordinal) &&
        (path.Length == root.Length || root.Length == 3 || path[root.Length] == '\\');

    private static bool ValidPath(string? path)
    {
        if (path is not { Length: >= 3 and <= 32760 } || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            return false;
        if (path.Length == 3) return true;

        ReadOnlySpan<char> tail = path.AsSpan(3);
        int depth = 0;
        foreach (var range in tail.Split('\\'))
        {
            var component = tail[range];
            if (++depth > 64 || component.Length is < 1 or > 255 || char.IsWhiteSpace(component[0]) ||
                char.IsWhiteSpace(component[^1]) || component[^1] == '.' || component.ContainsAny("/:*?\"<>|%"))
                return false;
            foreach (char c in component)
                if (char.IsControl(c)) return false;

            int extension = component.IndexOf('.');
            var stem = (extension < 0 ? component : component[..extension]).TrimEnd();
            if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("CLOCK$", StringComparison.OrdinalIgnoreCase))
                return false;
            if (stem.Length == 4 && (char.IsAsciiDigit(stem[3]) || stem[3] is '¹' or '²' or '³') &&
                (stem[..3].Equals("COM", StringComparison.OrdinalIgnoreCase) || stem[..3].Equals("LPT", StringComparison.OrdinalIgnoreCase)))
                return false;
        }
        return true;
    }
}
