using System.Text;
using System.Text.Json.Nodes;
using PoolWatch.Core.Storage.Preparation;

namespace PoolWatch.Tests.Storage.Preparation;

public sealed class PreparationSectionTests
{
    private static JsonObject Catalogue() => JsonNode.Parse(File.ReadAllBytes(Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "preparation-catalogue.json")))!.AsObject();

    private static JsonObject Seed() => Catalogue()["metadata"]!["preparation"]!.AsObject();

    private static IReadOnlySet<string> Variants() => Catalogue()["variants"]!.AsArray()
        .Select(variant => variant!["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);

    private static PreparationSection? Load(JsonObject section, params string[] variants) =>
        Load(section.ToJsonString(), variants);

    private static PreparationSection? Load(string section, params string[] variants) =>
        PreparationSection.Load(Encoding.UTF8.GetBytes(section), Variants(), variants);

    [Fact]
    public void TheShippedSectionLoadsWithItsBoundedReadPlan()
    {
        var seed = Seed();
        var plan = Assert.IsType<PreparationSection>(Load(seed, "v04", "v06"));
        Assert.Equal(14, plan.Harnesses.Count);
        Assert.Equal(23, plan.Caches.Count);
        Assert.Equal(64, plan.Digest.Length);
        Assert.Equal(plan.Digest, Load(seed)!.Digest);

        var toolTemp = Assert.Single(plan.Roots, r => r.Purpose == PreparationPurpose.ToolTemporary);
        Assert.Equal("codex", toolTemp.HarnessId);
        Assert.Equal(PreparationBase.UserProfile, toolTemp.Base);
        Assert.Equal(@".codex\tmp", toolTemp.Suffix);
        Assert.Equal(PreparationTier.Direct, toolTemp.Tier);
        var repositories = plan.Roots.Where(r => r.Purpose == PreparationPurpose.Repository).ToArray();
        Assert.Equal(2, repositories.Length);
        Assert.All(repositories, r => Assert.Equal(6, r.MaxDepth));
        var disks = plan.Roots.Where(r => r.HarnessId is "docker" or "wsl" && r.Purpose != PreparationPurpose.Marker).ToArray();
        Assert.Equal(3, disks.Length);
        Assert.All(disks, r =>
        {
            Assert.Equal(PreparationPurpose.DiskImage, r.Purpose);
            Assert.EndsWith(".vhdx", r.Suffix, StringComparison.Ordinal);
            Assert.Equal(PreparationTier.AttributeOnly, r.Tier);
        });
        Assert.Equal(3, plan.TempRoots.Count(r => r.Excluded));
        Assert.DoesNotContain(plan.Roots, r => r.Suffix.Contains("SoftwareDistribution", StringComparison.Ordinal) ||
            r.Suffix.Contains("DeliveryOptimization", StringComparison.Ordinal) || r.Suffix.Contains("WinREAgent", StringComparison.Ordinal));
        Assert.Equal(plan.Roots.Count, plan.Roots.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"X:\Elsewhere")]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\C:\Windows\Temp")]
    [InlineData(@"%USERPROFILE%")]
    [InlineData(@"%USERPROFILE%\Documents")]
    [InlineData(@"%USERPROFILE%\..\Temp")]
    [InlineData(@"%LOCALAPPDATA%\Packages\prefix*\LocalState")]
    [InlineData(@"%LOCALAPPDATA%\Microsoft\Windows\INetCache:alternate")]
    [InlineData(@"%TEMP% ")]
    [InlineData(@"%LOCALAPPDATA%\npm-cache-next")]
    [InlineData(@"%LOCALAPPDATA%\npm-cache\..\Outside")]
    [InlineData(@"%LOCALAPPDATA%\npm-cache\A\B\C")]
    [InlineData(@"%LOCALAPPDATA%\npm-cache\v2.")]
    [InlineData(@"%LOCALAPPDATA%\npm-cache\COM1.data")]
    [InlineData(@"%LOCALAPPDATA%\npm-cache\v2:ads")]
    [InlineData(@"%LOCALAPPDATA%\npm-cache\*")]
    public void ACacheDefaultOutsideItsPurposeRejectsTheWholeSection(string path)
    {
        var seed = Seed();
        seed["caches"]![0]!["defaultPath"] = path;
        Assert.Null(Load(seed));
    }

    [Theory]
    [InlineData("BAD-NAME")]
    [InlineData("USERPROFILE")]
    [InlineData("PIP_CACHE_DIR")]
    public void ACacheVariableMustBeApprovedForThatCache(string variable)
    {
        var seed = Seed();
        seed["caches"]![0]!["envVar"] = variable;
        Assert.Null(Load(seed));
    }

    [Fact]
    public void RevisionMustBeAGenuineDateAndPositiveSequence()
    {
        var seed = Seed();
        seed["revision"] = "2026-02-29.1";
        Assert.Null(Load(seed));
        seed["revision"] = "2026-12-15.0";
        Assert.Null(Load(seed));
    }

    [Fact]
    public void FormatFieldsAndKeysAreStrict()
    {
        var seed = Seed();
        string valid = seed.ToJsonString();
        Assert.Null(Load(valid.Insert(1, "\"format\":1,")));
        Assert.Null(Load(valid.Replace("\"confirmed\"", "\"confirmed\",\"confidence\":\"confirmed\"", StringComparison.Ordinal)));
        Assert.Null(Load(valid.Replace("\"format\":1", "\"format\":2", StringComparison.Ordinal)));
        seed["harnesses"]![0]!.AsObject().Remove("notes");
        Assert.Null(Load(seed));
        seed = Seed();
        seed["caches"]![0]!["command"] = "example";
        Assert.Null(Load(seed));
        seed = Seed();
        seed["tempRoots"]![0]!.AsObject().Remove("needsAdmin");
        Assert.Null(Load(seed));
    }

    [Fact]
    public void DuplicateIdsOverlongRecordsAndOversizedSectionsRejectWhole()
    {
        var seed = Seed();
        seed["harnesses"]!.AsArray().Add(seed["harnesses"]![0]!.DeepClone());
        Assert.Null(Load(seed));
        seed = Seed();
        seed["harnesses"]![0]!["notes"] = new string('a', 201);
        Assert.Null(Load(seed));
        Assert.Null(Load(Seed().ToJsonString().Insert(1, new string(' ', PreparationSection.MaxBytes))));
    }

    [Fact]
    public void ANewerSectionCanBePinnedIfItStillKeepsSavedVariants()
    {
        var seed = Seed();
        var previous = Assert.IsType<PreparationSection>(Load(seed, "v04", "v06"));
        seed["revision"] = "2027-01-01.1";
        var newer = Assert.IsType<PreparationSection>(Load(seed, "v04", "v06"));
        Assert.NotEqual(previous.Digest, newer.Digest);
        seed["harnesses"]!.AsArray().Remove(seed["harnesses"]!.AsArray()
            .Single(h => h!["id"]!.GetValue<string>() == "claude-code"));
        Assert.NotNull(Load(seed, "v04"));
        Assert.Null(Load(seed, "v04", "v06"));
    }

    [Fact]
    public void PreparationCannotRebindAnInstallationVariantOrAddAnUnapprovedWalk()
    {
        var seed = Seed();
        seed["harnesses"]![1]!["variantIds"] = JsonNode.Parse("""["v06"]""");
        Assert.Null(Load(seed));
        seed = Seed();
        seed["repositoryRoots"]!.AsArray().Add(@"%USERPROFILE%\Documents");
        Assert.Null(Load(seed));
        seed = Seed();
        seed["tempRoots"]!.AsArray().First(r => r!["id"]!.GetValue<string>() == "update-downloads")!["needsAdmin"] = false;
        Assert.Null(Load(seed));
    }
}
