using System.Globalization;
using System.Text.Json;
using PoolWatch.Core.Storage;
using PoolWatch.Engine.Storage;

namespace PoolWatch.AppTests;

public sealed class StorageKnowledgeContractTests
{
    [Theory]
    [InlineData("storage-2026-12-14.2.json")]
    [InlineData("storage-2026-12-14.3.json")]
    public void DeployedCatalogueIsACompatibleSuccessorOfThePreviousSnapshot(string fixture)
    {
        var previous = ReadCatalogue(Path.Combine("Fixtures", fixture));
        var deployed = ReadCatalogue(StorageInstallationCatalogue.RelativePath);

        Assert.True(previous.IsCompatibleSuccessor(deployed),
            $"Storage catalogue {deployed.Revision} must preserve observations from {previous.Revision}.");
    }

    [Fact]
    public void ResearchExamplesAndSamplesReferenceKnownSourcesAndVariants()
    {
        using var document = ReadResearch();
        var research = document.RootElement;
        var catalogue = ReadCatalogue(StorageInstallationCatalogue.RelativePath);
        var candidates = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var source in Entries(research, "sources"))
        {
            Https(source, "url");
            Text(source, "selection");
            var names = Entries(source, "candidates").Select(entry => NonBlank(entry.GetString())).ToArray();
            var distinct = names.ToHashSet(StringComparer.Ordinal);
            Assert.Equal(names.Length, distinct.Count);
            Assert.True(candidates.TryAdd(Text(source, "id"), distinct));
        }

        foreach (var example in Entries(research, "examples"))
        {
            if (example.GetProperty("acp").ValueKind != JsonValueKind.Null)
                Assert.Contains(Text(example, "acp"), candidates["acp"]);
            Assert.Contains(Text(example, "skills"), candidates["skills"]);
            Text(example, "distinction");
            foreach (var variant in Entries(example, "variants"))
                Assert.NotNull(catalogue.Knowledge.Variant(NonBlank(variant.GetString())));
        }

        foreach (var sample in Entries(research, "npmSamples"))
        {
            string variant = Text(sample, "variant");
            string identity = Text(sample, "identity");
            var rule = Assert.Single(catalogue.RulesFor("globalPackage"), item => item.Variant == variant && item.Identity == identity);
            Assert.Equal(rule.Command, Text(sample, "command"));
            Https(sample, "source");
        }

        var recommendations = Entries(research, "agentRecommendations");
        var expected = new[] { StorageKnowledge.AgentVariant(AgentChoice.Codex)!, StorageKnowledge.AgentVariant(AgentChoice.ClaudeCode)! };
        Assert.Equal(expected.Order(StringComparer.Ordinal),
            recommendations.Select(entry => Text(entry, "variant")).Order(StringComparer.Ordinal));
        Assert.All(recommendations, entry => Https(entry, "url"));
    }

    [Fact]
    public void ResearchRecordsTheReviewDateAndOrdersItsEvidence()
    {
        using var document = ReadResearch();
        var research = document.RootElement;
        Assert.Equal(1, research.GetProperty("format").GetInt32());
        Assert.True(DateOnly.TryParseExact(Text(research, "reviewed"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _));
        Text(research, "purpose");

        var priority = Entries(research, "evidencePriority");
        for (int index = 0; index < priority.Length; index++)
        {
            Assert.Equal(index + 1, priority[index].GetProperty("rank").GetInt32());
            Text(priority[index], "source");
            Text(priority[index], "use");
        }

        foreach (string section in new[] { "environment", "timeline" })
        {
            foreach (var entry in Entries(research, section))
            {
                Text(entry, "subject");
                Https(entry, "url");
                if (section == "environment") Text(entry, "limit");
            }
        }
    }

    private static StorageInstallationCatalogue ReadCatalogue(string relativePath) =>
        Assert.IsType<StorageInstallationCatalogue>(StorageInstallationCatalogue.Parse(
            File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, relativePath))));

    private static JsonDocument ReadResearch() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(
        TrayIconsTests.RepoRoot(), "knowledge", "storage", "research.json")),
        new JsonDocumentOptions { AllowDuplicateProperties = false });

    private static JsonElement[] Entries(JsonElement entry, string name)
    {
        var items = entry.GetProperty(name).EnumerateArray().ToArray();
        Assert.NotEmpty(items);
        return items;
    }

    private static string Text(JsonElement entry, string name) => NonBlank(entry.GetProperty(name).GetString());

    private static string NonBlank(string? text)
    {
        Assert.False(string.IsNullOrWhiteSpace(text));
        return text!;
    }

    private static void Https(JsonElement entry, string name) =>
        Assert.True(Uri.TryCreate(Text(entry, name), UriKind.Absolute, out var link) &&
            link.Scheme == Uri.UriSchemeHttps && link.UserInfo.Length == 0);
}
