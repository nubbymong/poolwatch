using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.AppTests.Storage.Preparation;

public sealed class PreparationMetadataTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, "preparation-meta-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void Native_exact_lookup_reads_only_the_requested_leaf_by_type()
    {
        string target = Path.Combine(root, "target.bin");
        File.WriteAllBytes(target, [1, 2, 3, 4, 5]);
        File.WriteAllBytes(Path.Combine(root, "other.bin"), [1]);
        string empty = Directory.CreateDirectory(Path.Combine(root, "folder")).FullName;
        var source = new Enumerator();

        var file = source.ReadExact(root, target, PreparationEntryKind.File);
        Assert.Equal(DirectoryReadState.Complete, file.Read.State);
        Assert.Equal(5, file.Entry?.Length);
        Assert.False(file.Entry?.IsDirectory);
        var folder = source.ReadExact(root, empty, PreparationEntryKind.Directory);
        Assert.Equal(DirectoryReadState.Complete, folder.Read.State);
        Assert.True(folder.Entry?.IsDirectory);

        Assert.Null(source.ReadExact(root, empty, PreparationEntryKind.File).Entry);
        var missing = source.ReadExact(root, Path.Combine(root, "missing.bin"), PreparationEntryKind.File);
        Assert.Equal(DirectoryReadState.Complete, missing.Read.State);
        Assert.Null(missing.Entry);
    }

    [Fact]
    public void Exact_lookup_does_not_follow_an_intermediate_junction()
    {
        string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        string link = Path.Combine(root, "link");
        File.WriteAllBytes(Path.Combine(target, "marker"), [1]);
        Links.Junction(link, target);
        try
        {
            var result = new Enumerator().ReadExact(root, Path.Combine(link, "marker"), PreparationEntryKind.File);
            Assert.Equal(DirectoryReadState.Skipped, result.Read.State);
            Assert.Equal(ReasonCode.ReparsePoint, result.Read.Reason);
            Assert.Null(result.Entry);
        }
        finally
        {
            Assert.True(Links.DeleteLinkOnly(link));
        }
    }

    [Fact]
    public void One_wildcard_component_does_not_descend_an_extra_level()
    {
        string shallow = Directory.CreateDirectory(Path.Combine(root, "packages", "one", "state")).FullName;
        string deep = Directory.CreateDirectory(Path.Combine(root, "packages", "two", "deeper", "state")).FullName;
        File.WriteAllBytes(Path.Combine(shallow, "image.vhdx"), [1, 2]);
        File.WriteAllBytes(Path.Combine(deep, "image.vhdx"), [1, 2, 3]);

        var source = new Enumerator();
        var hits = new List<(string, long)>();
        var result = source.ReadPattern(root, Path.Combine(root, "packages", "*", "state", "image.vhdx"), PreparationEntryKind.File,
            (path, entry) => hits.Add((path, entry.Length)));
        Assert.Equal(DirectoryReadState.Complete, result.State);
        Assert.Equal([(Path.Combine(shallow, "image.vhdx"), 2L)], hits);
    }

    [Theory]
    [InlineData(@"C:\approved\*\*\image.vhdx")]
    [InlineData(@"C:\approved\foo*\image.vhdx")]
    [InlineData(@"C:\approved\*\..\image.vhdx")]
    [InlineData(@"C:\other\*\image.vhdx")]
    public void Unsafe_patterns_are_rejected_before_any_checkpoint(string pattern)
    {
        var result = new Enumerator().ReadPattern(@"C:\approved", pattern, PreparationEntryKind.File, (_, _) => { },
            _ => throw new InvalidOperationException("A rejected path must not start a read"));
        Assert.Equal(ReasonCode.InvalidParameter, result.Reason);
    }

    [Fact]
    public void Harness_marker_and_install_are_independent()
    {
        string profile = Path.Combine(root, "profile");
        string local = Path.Combine(root, "local");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(local);
        var catalogue = ReadSeed();
        var fake = new MarkerFixture();
        var detector = new HarnessDetector(fake);
        string? Resolve(PreparationBase value) => value switch
        {
            PreparationBase.UserProfile => profile,
            PreparationBase.LocalAppData => local,
            _ => null
        };
        HarnessFact Codex() => Assert.Single(detector.Detect(catalogue, Resolve, new HashSet<string> { "v04" }, new Budget()),
            h => h.Id == "codex");
        string marker = Path.Combine(profile, ".codex");
        string target = Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        fake.Entries[target] = new(new DirectoryReadResult(DirectoryReadState.Failed, ReasonCode.Denied, 5), null);
        Assert.Equal(new HarnessFact("codex", HarnessEvidence.Unknown, false, true) { EvidenceGap = true }, Codex());

        fake.Entries[target] = Present(FileAttributes.Normal);
        Assert.Equal(new HarnessFact("codex", HarnessEvidence.Verified, true, true), Codex());

        fake.Entries[marker] = Present(FileAttributes.Directory);
        Assert.Equal(HarnessEvidence.Verified, Codex().Evidence);

        fake.Entries.Remove(target);
        Assert.Equal(HarnessEvidence.Trace, Codex().Evidence);

        fake.Entries[marker] = new(new DirectoryReadResult(DirectoryReadState.Failed, ReasonCode.Denied, 5), null);
        Assert.Equal(new HarnessFact("codex", HarnessEvidence.Unknown, false, true) { EvidenceGap = true }, Codex());
    }

    [Fact]
    public void Verified_harness_does_not_get_a_readable_size_from_its_marker()
    {
        const string profile = @"C:\example-profile";
        const string local = @"C:\example-local";
        const string marker = profile + @"\.codex";
        const string expectedLocation = marker + @"\tmp";
        var fake = new MarkerFixture();
        fake.Entries[local + @"\Programs\OpenAI\Codex\bin\codex.exe"] = Present(FileAttributes.Normal);
        fake.Entries[marker] = Present(FileAttributes.Directory);
        fake.Entries[expectedLocation] = new(new DirectoryReadResult(DirectoryReadState.Failed, ReasonCode.Denied, 5), null);
        var detector = new HarnessDetector(fake);
        string? Resolve(PreparationBase kind) => kind switch
        {
            PreparationBase.UserProfile => profile,
            PreparationBase.LocalAppData => local,
            _ => null
        };
        HarnessFact Codex() => Assert.Single(detector.Detect(ReadSeed(), Resolve, new HashSet<string>(), new Budget()), h => h.Id == "codex");

        var denied = Codex();
        Assert.Equal(HarnessEvidence.Verified, denied.Evidence);
        Assert.True(denied.NoReadableLocation);
        Assert.False(denied.ExpectedAbsent);
        Assert.True(denied.EvidenceGap);

        fake.Entries[expectedLocation] = Present(FileAttributes.Directory);
        var present = Codex();
        Assert.Equal(HarnessEvidence.Verified, present.Evidence);
        Assert.False(present.NoReadableLocation);
        Assert.False(present.EvidenceGap);

        fake.Entries[expectedLocation] = new(new DirectoryReadResult(DirectoryReadState.Failed, ReasonCode.Vanished, 3), null);
        var absent = Codex();
        Assert.True(absent.NoReadableLocation);
        Assert.True(absent.ExpectedAbsent);
        Assert.False(absent.EvidenceGap);
    }

    [Theory]
    [InlineData(false, HarnessEvidence.Trace)]
    [InlineData(true, HarnessEvidence.Verified)]
    public void Unreadable_companion_marker_is_a_gap_even_with_other_evidence(bool installed, HarnessEvidence expected)
    {
        const string profile = @"C:\example-profile";
        var fake = new MarkerFixture();
        fake.Entries[profile + @"\.claude"] = Present(FileAttributes.Directory);
        fake.Entries[profile + @"\.claude.json"] = new(new DirectoryReadResult(DirectoryReadState.Failed, ReasonCode.Denied, 5), null);
        if (installed) fake.Entries[profile + @"\.local\bin\claude.exe"] = Present(FileAttributes.Normal);
        var result = Assert.Single(new HarnessDetector(fake).Detect(ReadSeed(),
            kind => kind == PreparationBase.UserProfile ? profile : null, new HashSet<string>(), new Budget()),
            h => h.Id == "claude-code");
        Assert.Equal(expected, result.Evidence);
        Assert.True(result.EvidenceGap);
    }

    private static PreparationMetadataResult Present(FileAttributes attributes) =>
        new(new DirectoryReadResult(DirectoryReadState.Complete), new(attributes, 1, 4096, 0, 1));

    private static StorageInstallationCatalogue ReadSeed()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "knowledge", "storage", "installation-catalogue.json");
        return StorageInstallationCatalogue.Parse(File.ReadAllBytes(path))!;
    }

    private sealed class MarkerFixture : IPreparationMetadataSource
    {
        internal Dictionary<string, PreparationMetadataResult> Entries { get; } = new(StringComparer.Ordinal);

        public PreparationMetadataResult ReadExact(string approvedRoot, string absolutePath, PreparationEntryKind kind,
            BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default)
        {
            Assert.StartsWith(approvedRoot + "\\", absolutePath, StringComparison.Ordinal);
            if (absolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) Assert.Equal(PreparationEntryKind.File, kind);
            return Entries.GetValueOrDefault(absolutePath, new(new DirectoryReadResult(DirectoryReadState.Complete), null));
        }

        public DirectoryReadResult ReadPattern(string approvedRoot, string absolutePattern, PreparationEntryKind kind, PreparationMatchVisitor visit,
            BatchCheckpoint? checkpoint = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The current harness markers are literal");
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
