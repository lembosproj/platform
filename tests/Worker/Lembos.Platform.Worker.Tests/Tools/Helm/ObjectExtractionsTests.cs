using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using Lembos.Platform.Worker.Tools.Helm.Workflows;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>What the status step reads for a chart's extract outputs, and whether it runs the chart's tests first.</summary>
[TestClass]
public class ObjectExtractionsTests
{
    // Why: the tests run before anything is read from what a chart installed, so a value they wait for is there. Run for
    // a chart with none, every deploy would cost a call that says nothing; skipped for one with tests, an extract output
    // would be read before what it reads exists.
    [TestMethod]
    public void AReleaseHasTests_OnlyWhereAHookSaysTest()
    {
        // Given
        const string withTest = """
            ---
            # Source: web/templates/tests/test-connection.yaml
            apiVersion: v1
            kind: Pod
            metadata:
              name: web-test
              annotations:
                "helm.sh/hook": test
            """;
        const string withMigration = """
            ---
            # Source: web/templates/migrate.yaml
            apiVersion: batch/v1
            kind: Job
            metadata:
              name: web-migrate
              annotations:
                "helm.sh/hook": pre-upgrade,pre-install
            """;

        // When / Then
        Assert.IsTrue(ReleaseTests.ArePresent(withTest));
        Assert.IsTrue(ReleaseTests.ArePresent(withMigration.Replace("pre-upgrade,pre-install", "pre-install, test-success")));
        Assert.IsFalse(ReleaseTests.ArePresent(withMigration));
        Assert.IsFalse(ReleaseTests.ArePresent(string.Empty));
    }

    // Why: the path is walked as the Orchestrator parsed it. A step that missed a list index, or read a member of a list,
    // would hand a consumer another field's value, or a value from an object the output never named.
    [TestMethod]
    public void APath_IsWalkedStepByStep_AndAMissingStepFindsNothing()
    {
        // Given
        var ingress = JsonNode.Parse("""
            {"status":{"loadBalancer":{"ingress":[{"hostname":"web.elb.example.com"}]}},
             "metadata":{"annotations":{"kubernetes.io/ingress.class":"alb"}}}
            """);
        ObjectPathStep[] hostname =
            [new("status", null), new("loadBalancer", null), new("ingress", null), new(null, 0), new("hostname", null)];

        // When / Then
        Assert.AreEqual("web.elb.example.com", ObjectExtractions.At(ingress, hostname)!.GetValue<string>());
        Assert.AreEqual("alb", ObjectExtractions.At(ingress, [new("metadata", null), new("annotations", null), new("kubernetes.io/ingress.class", null)])!.GetValue<string>());
        Assert.IsNull(ObjectExtractions.At(ingress, [.. hostname[..3], new(null, 1), hostname[4]]));
        Assert.IsNull(ObjectExtractions.At(ingress, [new("status", null), new(null, 0)]));
    }

    // Why: a controller writes an object's status after Helm returns. Read once per output, two outputs of one object
    // could come from two versions of it, and the apply would publish fields that were never true together.
    [TestMethod]
    public async Task TwoOutputsOfOneObject_AreReadFromOneReading()
    {
        // Given
        var reads = 0;
        ObjectExtraction Of(string output, params ObjectPathStep[] path) =>
            new(output, "v1", "Service", "web", string.Join('.', path.Select(step => step.Member)), path);
        var extractions = new[]
        {
            Of("version", new("metadata", null), new("resourceVersion", null)),
            Of("name", new("metadata", null), new("name", null))
        };

        // When
        var (values, lines) = await ObjectExtractions.ReadAsync(extractions, (_, _) =>
        {
            reads++;
            var version = reads.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var service = new JsonObject { ["metadata"] = new JsonObject { ["name"] = "web", ["resourceVersion"] = version } };
            return Task.FromResult(new ObjectReading(service, null));
        }, CancellationToken.None);

        // Then
        Assert.AreEqual(1, reads);
        Assert.AreEqual("1", values["version"]!.GetValue<string>());
        Assert.AreEqual("web", values["name"]!.GetValue<string>());
        Assert.HasCount(2, lines);
    }

    // Why: an object that cannot be read says so for every output that named it, each in its own line.
    [TestMethod]
    public async Task AnObjectThatIsNotThere_IsSaidForEachOfItsOutputs()
    {
        // Given
        ObjectPathStep[] path = [new("status", null)];
        var extractions = new[]
        {
            new ObjectExtraction("a", "v1", "Service", "web", "status", path),
            new ObjectExtraction("b", "v1", "Service", "web", "status", path)
        };

        // When
        var (values, lines) = await ObjectExtractions.ReadAsync(
            extractions, (_, _) => Task.FromResult(ObjectReading.Not("there is no Service 'web'.")), CancellationToken.None);

        // Then
        Assert.AreEqual(0, values.Count);
        Assert.AreEqual("'a' was not read: there is no Service 'web'.", lines[0]);
        Assert.AreEqual("'b' was not read: there is no Service 'web'.", lines[1]);
    }
}
