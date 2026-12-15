using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Engine.Storage.Preparation;

namespace PoolWatch.AppTests;

public class PreparationLocationsTests
{
    private static PreparationRoot Override => new("example:override", PreparationPurpose.Cache,
        PreparationBase.ApprovedCacheOverride, "", PreparationTier.Bounded, 6, PreparationEvidence.CacheOverride,
        PreparationCoverage.Planned, EnvVar: "CACHE");

    [Theory]
    [InlineData(@"C:\Users\Example")]
    [InlineData(@"C:\Users\Example\Documents")]
    [InlineData(@"C:\Users\Example\.codex")]
    [InlineData(@"C:\Users\Example\cache\..\private")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Users\Example\bad:stream\cache")]
    [InlineData(@"\\host\share\cache")]
    [InlineData(@"\\?\C:\cache")]
    [InlineData(@"F:\")]
    [InlineData(@"D:\Team\Personal")]
    public void RejectsUntrustedOverrideBeforeReading(string path)
    {
        var known = new PreparationLocations(@"C:\Users\Example", @"C:\Windows", _ => path);
        Assert.Null(known.Resolve(Override));
    }

    [Fact]
    public void AllowsOnlyRecognisableLocalOverridesAndAlwaysKeepsTheDefault()
    {
        var known = new PreparationLocations(@"C:\Users\Example", @"C:\Windows", name => name == "CACHE" ? @"C:\Users\Example\.cache\pip" : null);
        Assert.Equal(@"C:\Users\Example\.cache\pip", known.Resolve(Override));
        Assert.Equal(@"C:\Users\Example\AppData\Local\Temp", known.Base(PreparationBase.UserTemp));
        Assert.Equal(@"C:\Users\Example\AppData\Roaming", known.Base(PreparationBase.AppData));
    }

    [Fact]
    public void IdenticalAndNestedRootsHaveOneOwner()
    {
        var known = new PreparationLocations(@"C:\Users\Example", @"C:\Windows", _ => null);
        var root = Override with { Id = "a", Base = PreparationBase.LocalAppData, Suffix = "Cache" };
        var map = known.Build([root, root with { Id = "b", Suffix = "CACHE" },
            root with { Id = "c", Suffix = @"Cache\part" }, root with { Id = "d", Suffix = "CacheMore" }]);
        Assert.Equal("a", map["b"].DuplicateOf);
        Assert.Equal(@"C:\Users\Example\AppData\Local\Cache\part", Assert.Single(map["a"].Nested));
        Assert.Empty(map["d"].Nested);
    }
}
