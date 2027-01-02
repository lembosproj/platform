using System.Text.Json.Nodes;
using Lembos.AppHost.Platform;

namespace Lembos.AppHost.Tests;

/// <summary>
/// The platform contract as the chart takes it.
/// </summary>
/// <remarks>
/// The chart in lembosproj/deploy copies <c>contracts/platform-values.schema.json</c> into its own
/// <c>values.schema.json</c> and its CI compares the two, so this file is the one place a setting added to
/// <see cref="PlatformConfig"/> has to reach for the chart to learn of it.
/// </remarks>
[TestClass]
public class PlatformValuesSchemaTests
{
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Lembos.slnx was not found above the test directory.");
    }

    // Why: the committed file is what the chart reads, and nothing else compares it to the type. A section
    // added here and not exported is a key the chart would refuse with no test saying why.
    [TestMethod]
    public void TheCommittedContract_IsWhatTheGeneratorWrites()
    {
        var path = Path.Combine(RepositoryRoot(), PlatformValuesSchema.DefaultOutput);

        Assert.AreEqual(
            PlatformValuesSchema.Render(),
            File.ReadAllText(path),
            $"{PlatformValuesSchema.DefaultOutput} is stale. Run ./scripts/export-platform-schema.sh and commit the diff.");
    }

    // Why: the chart's platform section carries what an installation decides. The gateway is this host's own
    // and Identity's listener is a chart value of Identity's own; offering them under `platform` would be two
    // keys the chart accepts and never sends.
    [TestMethod]
    public void TheSectionsTheChartDistributes_AreInTheSchema_AndTheAppHostsOwnAreNot()
    {
        var sections = PlatformValuesSchema.Build()["properties"]!.AsObject().Select(section => section.Key).ToList();

        CollectionAssert.AreEquivalent(
            new[] { "userManagement", "directory", "integrations", "workflowTriggers", "transcripts", "audit", "drift", "documentation", "mcp", "sampleData" },
            sections);
    }

    // Why: the services bind strictly, so a misspelled key leaves a setting on its default with nothing saying
    // so. The schema is where the chart learns that, and it has to say it for every section — a nested one
    // left open would accept `deprovisioning.maxRatios` and distribute a threshold that is not in force.
    [TestMethod]
    public void EverySection_RefusesUnknownKeys()
    {
        var open = new List<string>();

        void Walk(JsonObject schema, string path)
        {
            if (schema["properties"] is JsonObject properties)
            {
                if (schema["additionalProperties"] is not JsonValue closed || closed.GetValue<bool>())
                    open.Add(path);

                foreach (var property in properties)
                    Walk(property.Value!.AsObject(), $"{path}.{property.Key}");
            }
        }

        Walk(PlatformValuesSchema.Build(), "platform");

        Assert.IsEmpty(open, $"Sections accepting unknown keys: {string.Join(", ", open)}.");
    }

    // Why: the chart nests this schema under its own `platform` property, where a `$ref` pointing from this document's
    // root names a place that is not there — and Helm then refuses every values file, the default one included.
    [TestMethod]
    public void TheSchema_StandsOnItsOwn_WithNoReferences() =>
        Assert.DoesNotContain("$ref", PlatformValuesSchema.Render());

    // Why: the mode is the one string the whole platform has to agree on, and the two values it takes are
    // named in the validator. A schema that said "string" would let the chart distribute "Directory" and leave
    // every service to refuse it at startup, one at a time.
    [TestMethod]
    public void TheMode_IsAClosedSet()
    {
        var mode = PlatformValuesSchema.Build()["properties"]!["userManagement"]!["properties"]!["mode"]!;

        CollectionAssert.AreEquivalent(
            new[] { "SelfManaged", "DirectorySourced" },
            mode["enum"]!.AsArray().Select(value => value!.GetValue<string>()).ToList());
    }
}
