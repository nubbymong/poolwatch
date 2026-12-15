using System.Buffers.Binary;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;
using PoolWatch.Native;

namespace PoolWatch.AppTests.Storage.Preparation;

public sealed class EnumeratorTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(@"\\server\share\root")]
    [InlineData(@"\\?\C:\root")]
    [InlineData(@"\\.\C:\root")]
    [InlineData(@"C:root")]
    [InlineData(@"C:\root\..\other")]
    [InlineData(@"C:\root\aux.txt")]
    [InlineData(@"C:\root\dir:stream")]
    [InlineData(@"C:\root\dir.")]
    [InlineData(@"C:\root\dir\\child")]
    [InlineData(@"C:\root\dir*")]
    public void Unsafe_paths_do_not_probe_even_the_drive(string path)
    {
        var fake = new NativeFixture();
        var source = new Enumerator(fake);
        Assert.Equal(ReasonCode.InvalidParameter, source.OpenRoot(path).ReadDirectory(path, _ => { }).Reason);
        Assert.Equal(ReasonCode.InvalidParameter, source.OpenRoot(@"C:\root").ReadDirectory(path, _ => { }).Reason);
        Assert.Equal(0, fake.VolumeCalls);
    }

    [Theory]
    [InlineData(@"C:\rooted")]
    [InlineData(@"D:\root\child")]
    [InlineData(@"C:\Root\child")]
    public void Out_of_scope_paths_are_rejected_before_probing(string directory)
    {
        var fake = new NativeFixture();
        var result = new Enumerator(fake).OpenRoot(@"C:\root").ReadDirectory(directory, _ => { });
        Assert.Equal(ReasonCode.InvalidParameter, result.Reason);
        Assert.Equal(0, fake.VolumeCalls);
    }

    [Fact]
    public void Redirected_drive_fails_without_opening_a_directory()
    {
        var fake = new NativeFixture { Volume = null };
        var result = new Enumerator(fake).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", _ => { });
        Assert.Equal(ReasonCode.Network, result.Reason);
        Assert.Empty(fake.Opens);
    }

    [Fact]
    public void Names_and_metadata_stream_without_opening_entries()
    {
        var fake = new NativeFixture();
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 0,
        [
            new("."), new(".."), new("child", FileAttributes.Directory),
            new("junction", FileAttributes.Directory | FileAttributes.ReparsePoint),
            new("link", FileAttributes.ReparsePoint),
            new("offline", FileAttributes.Offline),
            new("recall", (FileAttributes)0x400000),
            new(new string('n', 255), Length: 89, Allocation: 4096, Time: long.MaxValue, Id: 431)
        ]));
        fake.Reads.Enqueue((DirectoryInformation.IdContinue, 18, []));
        var names = new List<string>();
        var source = new Enumerator(fake);
        var result = source.OpenRoot(@"C:\root").ReadDirectory(@"C:\root", entry =>
        {
            names.Add(entry.Name.ToString());
            if (entry.Name.Length == 255)
            {
                Assert.Equal(89, entry.Length);
                Assert.Equal(4096, entry.AllocationSize);
                Assert.Equal(0, entry.LastWriteFileTime);
                Assert.Equal(431UL, entry.FileId);
            }
            if (entry.Name.SequenceEqual("offline") || entry.Name.SequenceEqual("recall")) Assert.True(entry.IsOffline);
            if (entry.Name.SequenceEqual("junction") || entry.Name.SequenceEqual("link")) Assert.True(entry.IsReparsePoint);
        });
        Assert.Equal(DirectoryReadState.Complete, result.State);
        Assert.Equal(["child", "junction", "link", "offline", "recall", new string('n', 255)], names);
        Assert.Equal(2, fake.Opens.Count);
        Assert.Equal(@"\Device\HarddiskVolume1\", fake.Opens[0].Name);
        Assert.Equal("root", fake.Opens[1].Name);
        Assert.All(fake.Opens, open =>
        {
            Assert.Equal(0x00100081U, open.Access);
            Assert.Equal(1U, open.Share);
            Assert.Equal(0x00200021U, open.Options);
            Assert.Equal(0x00001000U, open.Attributes);
            Assert.True(open.Handle.IsClosed);
        });
        Assert.Equal(2, fake.ReadCalls);
    }

    [Fact]
    public void Ancestor_reparse_stops_before_opening_the_root_or_descendant()
    {
        var fake = new NativeFixture { ReparseOpen = 2 };
        var result = new Enumerator(fake).OpenRoot(@"C:\outer\root").ReadDirectory(@"C:\outer\root\child", _ => { });
        Assert.Equal(DirectoryReadState.Skipped, result.State);
        Assert.Equal(0xa0000003U, result.ReparseTag);
        Assert.Equal(2, fake.Opens.Count);
        Assert.Equal(0, fake.ReadCalls);
        Assert.All(fake.Opens, open => Assert.True(open.Handle.IsClosed));
    }

    [Theory]
    [InlineData(5, ReasonCode.Denied)]
    [InlineData(3, ReasonCode.Vanished)]
    [InlineData(32, ReasonCode.Locked)]
    public void Open_failure_is_data_and_releases_all_pins(int win32, ReasonCode reason)
    {
        var fake = new NativeFixture { FailedOpen = 3, OpenError = win32 };
        var result = new Enumerator(fake).OpenRoot(@"C:\outer").ReadDirectory(@"C:\outer\child", _ => { });
        Assert.Equal(DirectoryReadState.Failed, result.State);
        Assert.Equal(win32, result.Win32Error);
        Assert.Equal(reason, result.Reason);
        Assert.All(fake.Opens, open => Assert.True(open.Handle.IsClosed));
    }

    [Fact]
    public void Fallback_is_handle_only_and_sticks_within_one_root()
    {
        var fake = new NativeFixture();
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 50, []));
        fake.Reads.Enqueue((DirectoryInformation.FullRestart, 0, [new("file", Length: 3, Allocation: 4096, Id: 41)]));
        fake.Reads.Enqueue((DirectoryInformation.FullContinue, 18, []));
        fake.Reads.Enqueue((DirectoryInformation.FullRestart, 18, []));
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 18, []));
        var source = new Enumerator(fake);
        var root = source.OpenRoot(@"C:\root");
        var result = root.ReadDirectory(@"C:\root", entry =>
        {
            Assert.True(entry.Name.SequenceEqual("file"));
            Assert.Equal(3, entry.Length);
            Assert.Equal(4096, entry.AllocationSize);
            Assert.Equal(0UL, entry.FileId);
        });
        Assert.Equal(DirectoryReadState.Complete, result.State);
        Assert.True(result.UsedFallback);
        Assert.True(root.ReadDirectory(@"C:\root\child", _ => { }).UsedFallback);
        Assert.False(source.OpenRoot(@"C:\other").ReadDirectory(@"C:\other", _ => { }).UsedFallback);
    }

    [Fact]
    public void Partial_more_data_delivers_complete_records_and_grows_once_for_single_large_record()
    {
        var fake = new NativeFixture();
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 234, [new(new string('a', 40_000))]));
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 234, [new(new string('a', 40_000)), new("second")]));
        fake.Reads.Enqueue((DirectoryInformation.IdContinue, 18, []));
        var nameLengths = new List<int>();
        var result = new Enumerator(fake).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", entry => nameLengths.Add(entry.Name.Length));
        Assert.Equal(DirectoryReadState.Complete, result.State);
        Assert.Equal([40_000, 6], nameLengths);
        Assert.Equal([65_536, 262_144, 262_144], fake.BufferLengths);
    }

    [Fact]
    public void Stop_at_entry_4096_and_release_every_pin()
    {
        var fake = new NativeFixture();
        for (int i = 0; i < 8; i++)
            fake.Reads.Enqueue((i == 0 ? DirectoryInformation.IdRestart : DirectoryInformation.IdContinue,
                0, Enumerable.Repeat(new Record("x"), 512).ToArray()));
        int visited = 0, accounted = 0;
        var result = new Enumerator(fake, new FixtureTime()).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", _ => visited++, entries =>
        {
            Assert.InRange(entries, 0, 256);
            accounted += entries;
            return accounted < 4096;
        });
        Assert.Equal(DirectoryReadState.Stopped, result.State);
        Assert.Equal(4096, visited);
        Assert.Equal(visited, accounted);
        Assert.All(fake.Opens, open => Assert.True(open.Handle.IsClosed));
    }

    [Fact]
    public void Elapsed_time_checks_run_with_fewer_than_256_entries()
    {
        var fake = new NativeFixture();
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 0, [new("a"), new("b")]));
        var time = new FixtureTime();
        int seen = 0;
        var result = new Enumerator(fake, time).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", _ =>
        {
            seen++;
            time.Advance(TimeSpan.FromMilliseconds(20));
        }, entries => entries == 0);
        Assert.Equal(DirectoryReadState.Stopped, result.State);
        Assert.Equal(1, seen);
        Assert.Equal(1, fake.ReadCalls);
    }

    [Fact]
    public void Generated_fixture_streams_100000_entries()
    {
        const int buffers = 200, perBuffer = 500;
        var fake = new NativeFixture();
        var records = Enumerable.Repeat(new Record("f", Length: 4), perBuffer).ToArray();
        for (int i = 0; i < buffers; i++)
            fake.Reads.Enqueue((i == 0 ? DirectoryInformation.IdRestart : DirectoryInformation.IdContinue, 0, records));
        fake.Reads.Enqueue((DirectoryInformation.IdContinue, 18, []));
        long bytes = 0;
        int count = 0;
        var watch = Stopwatch.StartNew();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        int gen0 = GC.CollectionCount(0);
        var result = new Enumerator(fake).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", entry =>
        {
            bytes += entry.Length;
            count++;
        });
        Assert.Equal(DirectoryReadState.Complete, result.State);
        output.WriteLine($"Fixture: {count:N0} entries in {watch.Elapsed.TotalMilliseconds:F1} ms, " +
            $"{GC.GetAllocatedBytesForCurrentThread() - allocated:N0} managed bytes on the test thread, {GC.CollectionCount(0) - gen0} gen-0 collections.");
        Assert.Equal(100_000, count);
        Assert.Equal(400_000, bytes);
        Assert.Equal(buffers + 1, fake.ReadCalls);
        Assert.Equal(2, fake.Opens.Count);
    }

    [Fact]
    public void Native_reads_only_the_named_directory_on_isolated_scratch()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "preparation-" + Guid.NewGuid().ToString("N"));
        string child = Path.Combine(root, new string('p', 180), new string('q', 120));
        Directory.CreateDirectory(child);
        try
        {
            File.WriteAllBytes(Path.Combine(child, "sample.bin"), [1, 2, 3]);
            var session = new Enumerator().OpenRoot(root);
            var entries = new List<(string, long)>();
            var result = session.ReadDirectory(child, entry => entries.Add((entry.Name.ToString(), entry.Length)));
            Assert.Equal(new DirectoryReadResult(DirectoryReadState.Complete), result);
            Assert.Equal([("sample.bin", 3L)], entries);

            Assert.Equal(ReasonCode.Vanished, session.ReadDirectory(Path.Combine(child, "deleted"), _ => { }).Reason);
            var empty = Directory.CreateDirectory(Path.Combine(child, "empty")).FullName;
            Assert.Equal(DirectoryReadState.Complete, session.ReadDirectory(empty, _ => Assert.Fail("Empty directory delivered an entry")).State);
            Assert.Equal(ReasonCode.InvalidParameter, session.ReadDirectory(Path.Combine(child, "sample.bin"), _ => { }).Reason);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Native_never_enters_an_intermediate_junction()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "preparation-" + Guid.NewGuid().ToString("N"));
        string link = Path.Combine(root, "link");
        string target = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(target, "child"));
        try
        {
            Links.Junction(link, target);
            var source = new Enumerator();
            var names = new List<string>();
            Assert.Equal(DirectoryReadState.Complete, source.OpenRoot(root).ReadDirectory(root, entry =>
            {
                if (entry.IsReparsePoint) names.Add(entry.Name.ToString());
            }).State);
            Assert.Equal(["link"], names);

            var result = source.OpenRoot(link).ReadDirectory(Path.Combine(link, "child"), _ => Assert.Fail("Junction was entered"));
            Assert.Equal(DirectoryReadState.Skipped, result.State);
            Assert.Equal(ReasonCode.ReparsePoint, result.Reason);
            Assert.Equal(0xa0000003U, result.ReparseTag);
        }
        finally
        {
            Assert.True(Links.DeleteLinkOnly(link));
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Cancelled_io_cannot_deliver_its_buffer()
    {
        using var cancel = new CancellationTokenSource();
        var fake = new NativeFixture { DuringRead = cancel.Cancel };
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 0, [new("late")]));
        int seen = 0;
        var result = new Enumerator(fake).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", _ => seen++,
            cancellationToken: cancel.Token);
        Assert.Equal(DirectoryReadState.Stopped, result.State);
        Assert.Equal(0, seen);
        Assert.All(fake.Opens, open => Assert.True(open.Handle.IsClosed));
    }

    [Fact]
    public void Unavailable_fallback_fails_without_opening_a_search_path()
    {
        var fake = new NativeFixture();
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 124, []));
        fake.Reads.Enqueue((DirectoryInformation.FullRestart, 50, []));
        var result = new Enumerator(fake).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", _ => { });
        Assert.Equal(DirectoryReadState.Failed, result.State);
        Assert.Equal(50, result.Win32Error);
        Assert.True(result.UsedFallback);
        Assert.Equal(2, fake.Opens.Count);
    }

    [Fact]
    public void A_record_larger_than_the_grown_buffer_fails_without_retrying_again()
    {
        var fake = new NativeFixture();
        var record = new Record(new string('x', 140_000));
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 234, [record]));
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 234, [record]));
        var result = new Enumerator(fake).OpenRoot(@"C:\root").ReadDirectory(@"C:\root", _ => { });
        Assert.Equal(new DirectoryReadResult(DirectoryReadState.Failed, ReasonCode.MoreData, 234), result);
        Assert.Equal([65_536, 262_144], fake.BufferLengths);
    }

    [Fact]
    public void Exact_leaf_uses_one_filtered_query_on_the_pinned_parent_and_rejects_short_aliases()
    {
        var fake = new NativeFixture();
        fake.ExactResponses.Enqueue((0, new("real-file.bin", Length: 8)));
        var source = new Enumerator(fake);
        var alias = source.ReadExact(@"C:\approved", @"C:\approved\REAL-F~1.BIN", PreparationEntryKind.File);
        Assert.Equal(ReasonCode.InvalidParameter, alias.Read.Reason);
        Assert.Null(alias.Entry);
        Assert.Equal([(Leaf: "REAL-F~1.BIN", Ids: true)], fake.ExactRequests);
        Assert.Equal([@"\Device\HarddiskVolume1\", "approved"], fake.Opens.Select(row => row.Name));
        Assert.Equal(0, fake.ReadCalls);
        Assert.All(fake.Opens, open => Assert.True(open.Handle.IsClosed));
    }

    [Fact]
    public void Exact_leaf_falls_back_on_the_same_pinned_handle()
    {
        var fake = new NativeFixture();
        fake.ExactResponses.Enqueue((50, null));
        fake.ExactResponses.Enqueue((0, new("leaf.vhdx", Length: 7, Allocation: 4096)));
        var result = new Enumerator(fake).ReadExact(@"C:\approved", @"C:\approved\leaf.vhdx", PreparationEntryKind.File);
        Assert.Equal(DirectoryReadState.Complete, result.Read.State);
        Assert.True(result.Read.UsedFallback);
        Assert.Equal(7, result.Entry?.Length);
        Assert.Equal(4096, result.Entry?.AllocationSize);
        Assert.Equal([("leaf.vhdx", true), ("leaf.vhdx", false)], fake.ExactRequests);
        Assert.Equal(0, fake.ReadCalls);
        Assert.Equal(2, fake.Opens.Count);
    }

    [Fact]
    public void Wildcard_limit_applies_across_elapsed_time_checkpoints()
    {
        var fake = new NativeFixture();
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 0, Enumerable.Repeat(new Record("entry"), 400).ToArray()));
        var time = new FixtureTime();
        int seen = 0;
        var result = new Enumerator(fake, time).ReadPattern(@"C:\approved", @"C:\approved\*", PreparationEntryKind.File,
            (_, _) =>
            {
                seen++;
                if (seen == 13) time.Advance(TimeSpan.FromMilliseconds(20));
            });

        Assert.Equal(DirectoryReadState.Stopped, result.State);
        Assert.Equal(ReasonCode.MoreData, result.Reason);
        Assert.Equal(Enumerator.WildcardEntries, seen);
    }
    [Fact]
    public void Invalid_native_image_size_survives_the_exact_query_and_wildcard_projection()
    {
        var fake = new NativeFixture();
        fake.Reads.Enqueue((DirectoryInformation.IdRestart, 0, [new("distribution", FileAttributes.Directory)]));
        fake.Reads.Enqueue((DirectoryInformation.IdContinue, 18, []));
        fake.ExactResponses.Enqueue((0, new("image.vhdx", Length: -1, Allocation: 4096)));
        int found = 0;
        var result = new Enumerator(fake).ReadPattern(@"C:\approved", @"C:\approved\*\image.vhdx", PreparationEntryKind.File,
            (_, entry) =>
            {
                Assert.True(entry.HasInvalidSize);
                found++;
            });
        Assert.Equal(DirectoryReadState.Complete, result.State);
        Assert.Equal(1, found);
    }
    private sealed class FixtureTime : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        internal void Advance(TimeSpan elapsed) => ticks += elapsed.Ticks;
    }
    private sealed record Record(string Name, FileAttributes Attributes = FileAttributes.Normal, long Length = 0, long Allocation = 0,
        long Time = 0, ulong Id = 0);

    private sealed class NativeFixture : IDirectoryEnumerationNative
    {
        internal sealed record Open(string Name, SafeFileHandle Handle, uint Access, uint Share, uint Options, uint Attributes);

        public string? Volume { get; init; } = @"\Device\HarddiskVolume1";
        public int ReparseOpen { get; init; }
        public int FailedOpen { get; init; }
        public int OpenError { get; init; }
        public int VolumeCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public Action? DuringRead { get; init; }
        public List<Open> Opens { get; } = [];
        public List<int> BufferLengths { get; } = [];
        public Queue<(DirectoryInformation Class, int Error, Record[] Records)> Reads { get; } = new();
        public Queue<(int Error, Record? Record)> ExactResponses { get; } = new();
        public List<(string Leaf, bool Ids)> ExactRequests { get; } = [];

        public string? FixedVolume(string drive)
        {
            VolumeCalls++;
            return Volume;
        }

        public SafeFileHandle OpenDirectory(ReadOnlySpan<char> name, SafeFileHandle? parent, uint access, uint share, uint options,
            uint attributes, out int error)
        {
            if (parent is not null)
            {
                Assert.Same(Opens[^1].Handle, parent);
                Assert.False(parent.IsClosed);
            }
            var handle = new SafeFileHandle((IntPtr)(Opens.Count + 1), ownsHandle: false);
            Opens.Add(new(name.ToString(), handle, access, share, options, attributes));
            error = Opens.Count == FailedOpen ? OpenError : 0;
            return handle;
        }

        public int ReadAttributes(SafeFileHandle directory, out FileAttributes attributes, out uint reparseTag)
        {
            reparseTag = Opens.Count == ReparseOpen ? 0xa0000003U : 0;
            attributes = FileAttributes.Directory | (reparseTag != 0 ? FileAttributes.ReparsePoint : 0);
            return 0;
        }

        public int ReadExact(SafeFileHandle directory, ReadOnlySpan<char> leaf, bool ids, Span<byte> buffer, out int written)
        {
            Assert.Same(Opens[^1].Handle, directory);
            Assert.All(Opens.SkipWhile(open => open.Handle.IsClosed), open => Assert.False(open.Handle.IsClosed));
            ExactRequests.Add((leaf.ToString(), ids));
            var response = ExactResponses.Dequeue();
            written = response.Record is { } record ? WriteRecords([record], ids, buffer) : 0;
            return response.Error;
        }
        public int ReadDirectory(SafeFileHandle directory, DirectoryInformation info, Span<byte> buffer)
        {
            Assert.All(Opens.SkipWhile(open => open.Handle.IsClosed), open => Assert.False(open.Handle.IsClosed));
            ReadCalls++;
            BufferLengths.Add(buffer.Length);
            var read = Reads.Dequeue();
            Assert.Equal(read.Class, info);
            WriteRecords(read.Records, info is DirectoryInformation.IdRestart or DirectoryInformation.IdContinue, buffer);
            DuringRead?.Invoke();
            return read.Error;
        }

        private static int WriteRecords(Record[] records, bool id, Span<byte> buffer)
        {
            int header = id ? 104 : 68;
            int written = 0;
            for (int i = 0; i < records.Length; i++)
            {
                var record = records[i];
                int bytes = record.Name.Length * sizeof(char);
                if (buffer.Length < header) break;
                int next = (header + bytes + 7) & ~7;
                BinaryPrimitives.WriteInt32LittleEndian(buffer, i + 1 < records.Length ? next : 0);
                BinaryPrimitives.WriteInt64LittleEndian(buffer[24..], record.Time);
                BinaryPrimitives.WriteInt64LittleEndian(buffer[40..], record.Length);
                BinaryPrimitives.WriteInt64LittleEndian(buffer[48..], record.Allocation);
                BinaryPrimitives.WriteUInt32LittleEndian(buffer[56..], (uint)record.Attributes);
                BinaryPrimitives.WriteInt32LittleEndian(buffer[60..], bytes);
                if (id) BinaryPrimitives.WriteUInt64LittleEndian(buffer[96..], record.Id);
                if (buffer.Length < header + bytes) break;
                for (int j = 0; j < record.Name.Length; j++)
                    BinaryPrimitives.WriteUInt16LittleEndian(buffer[(header + j * sizeof(char))..], record.Name[j]);
                written += Math.Min(next, buffer.Length);
                if (buffer.Length < next) break;
                buffer = buffer[next..];
            }
            return written;
        }
    }
}
