using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PoolWatch.Engine.Storage;

namespace PoolWatch.AppTests;

public sealed class PreparationCatalogueTests
{
    private static byte[] Deployed() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, StorageInstallationCatalogue.RelativePath));

    [Fact]
    public void ShippedCatalogueIncludesTheSeedInTheFormatOneMetadataEnvelope()
    {
        using var document = JsonDocument.Parse(Deployed());
        Assert.Equal(1, document.RootElement.GetProperty("format").GetInt32());
        var section = document.RootElement.GetProperty("metadata").GetProperty("preparation");
        Assert.Equal("2026-12-15.1", section.GetProperty("revision").GetString());
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(StorageInstallationCatalogue.Parse(Deployed()));
        Assert.Equal("2026-12-15.1", catalogue.Preparation?.Revision);
        Assert.NotNull(catalogue.Knowledge.Variant("v04"));
    }

    [Fact]
    public void ACorruptReservedPreparationSectionRejectsTheWholeCatalogue()
    {
        var document = JsonNode.Parse(Deployed())!.AsObject();
        document["metadata"] = new JsonObject { ["preparation"] = "invalid section" };
        Assert.Null(StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
    }

    [Fact]
    public void AFormatOneCatalogueWithoutPreparationStillLoads()
    {
        var document = JsonNode.Parse(Deployed())!.AsObject();
        document.Remove("metadata");
        var catalogue = Assert.IsType<StorageInstallationCatalogue>(
            StorageInstallationCatalogue.Parse(Encoding.UTF8.GetBytes(document.ToJsonString())));
        Assert.Null(catalogue.Preparation);
    }
}
