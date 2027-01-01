using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Workflows.Inspection;

namespace Lembos.Platform.Worker.Tests.Workflows.Inspection;

/// <summary>A chart's top-level values as inputs — from its schema where it has one, else from its values (ADR018).</summary>
[TestClass]
public class HelmInterfaceTests
{
    private string _directory = null!;

    [TestInitialize]
    public void Setup() => _directory = Directory.CreateTempSubdirectory("lembos-chart-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    private SourceInterfaceReading Read(string values, string? schema = null)
    {
        File.WriteAllText(Path.Combine(_directory, "values.yaml"), values);

        if (schema is not null)
            File.WriteAllText(Path.Combine(_directory, "values.schema.json"), schema);

        return HelmInterface.Read(_directory);
    }

    // Why: most charts carry no schema, so the value values.yaml gives is the only evidence of a type — and it is
    // the default the module uses, which an author needs to see beside each input.
    [TestMethod]
    public void WithoutASchema_TypesAreInferredFromTheValues_AndEachValueIsTheDefault()
    {
        var reading = Read("""
            replicaCount: 2
            image:
              repository: nginx
              tag: "1.27"
              pullPolicy: IfNotPresent
            ports: []
            enabled: false
            ratio: 0.5
            nodeSelector: {}
            podAnnotations: ~
            """);

        Assert.AreSequenceEqual(
            ["replicaCount", "image", "ports", "enabled", "ratio", "nodeSelector", "podAnnotations"],
            reading.Inputs.Select(input => input.Name).ToList());
        Assert.AreEqual("""{"type":"integer"}""", reading.Inputs[0].TypeSchema);
        Assert.AreEqual("2", reading.Inputs[0].Default);

        var image = JsonNode.Parse(reading.Inputs[1].TypeSchema!)!;
        Assert.AreEqual("string", image["properties"]!["tag"]!["type"]!.GetValue<string>());
        Assert.AreEqual("""{"repository":"nginx","tag":"1.27","pullPolicy":"IfNotPresent"}""", reading.Inputs[1].Default);

        Assert.AreEqual("""{"type":"array"}""", reading.Inputs[2].TypeSchema);
        Assert.AreEqual("""{"type":"boolean"}""", reading.Inputs[3].TypeSchema);
        Assert.AreEqual("""{"type":"number"}""", reading.Inputs[4].TypeSchema);
        Assert.AreEqual("""{"type":"object"}""", reading.Inputs[5].TypeSchema);
        Assert.IsNull(reading.Inputs[6].TypeSchema);
        Assert.IsNull(reading.Inputs[6].Default);
        Assert.IsFalse(reading.PublishesOutputs);
        Assert.IsEmpty(reading.Outputs);
    }

    // Why: the two comment conventions charts use for their documentation are where an input's description lives.
    [TestMethod]
    public void Descriptions_AreReadFromParamAndHelmDocsComments()
    {
        var reading = Read("""
            ## @param replicaCount [number] How many pods run.
            ## @param image.tag The image tag — not a top-level value.
            replicaCount: 1

            # -- Where the service listens.
            # Applied to every port.
            service:
              port: 80

            undocumented: true
            """);

        Assert.AreEqual("How many pods run.", reading.Inputs.Single(input => input.Name == "replicaCount").Description);
        Assert.AreEqual("Where the service listens. Applied to every port.", reading.Inputs.Single(input => input.Name == "service").Description);
        Assert.IsNull(reading.Inputs.Single(input => input.Name == "undocumented").Description);
    }

    // Why: a schema is the chart's own statement of its types; its shared definitions are inlined so each input's
    // type stands alone, and what it requires is required.
    [TestMethod]
    public void WithASchema_ItsTypesAreUsed_DefinitionsInlined()
    {
        var reading = Read(
            "replicaCount: 1\nresources: {}\nextra: x\n",
            """
            {
              "$schema": "https://json-schema.org/draft-07/schema#",
              "type": "object",
              "required": ["replicaCount"],
              "definitions": {
                "quantity": { "type": "string", "pattern": "^[0-9]+m?$" }
              },
              "properties": {
                "replicaCount": { "type": "integer", "minimum": 0, "description": "Pods." },
                "resources": {
                  "type": "object",
                  "properties": { "cpu": { "$ref": "#/definitions/quantity" } }
                }
              }
            }
            """);

        Assert.AreSequenceEqual(["replicaCount", "resources", "extra"], reading.Inputs.Select(input => input.Name).ToList());
        Assert.IsTrue(reading.Inputs[0].Required);
        Assert.AreEqual("Pods.", reading.Inputs[0].Description);
        Assert.AreEqual("1", reading.Inputs[0].Default);

        var cpu = JsonNode.Parse(reading.Inputs[1].TypeSchema!)!["properties"]!["cpu"]!;
        Assert.AreEqual("string", cpu["type"]!.GetValue<string>());
        Assert.IsNull(cpu["$ref"]);
        Assert.AreEqual("""{"type":"string"}""", reading.Inputs[2].TypeSchema);
    }

    // Why: the schema is the chart author's. A description or a $ref that is not a string threw while the schema was
    // read, and the inspect failed and was retried to no purpose. Such a field is read as absent instead.
    [TestMethod]
    public void ASchemaFieldOfAnotherType_IsReadAsAbsent()
    {
        // When
        var reading = Read("a: 1\nb: x\n", """
            {"type":"object","properties":{
              "a":{"type":"integer","description":5},
              "b":{"$ref":{},"type":"string"}}}
            """);

        // Then
        Assert.IsNull(reading.Inputs.Single(input => input.Name == "a").Description);
        Assert.AreEqual("string", JsonNode.Parse(reading.Inputs.Single(input => input.Name == "b").TypeSchema!)!["type"]!.GetValue<string>());
    }

    // Why: a chart whose values cannot be parsed must be recorded as unreadable with the reason, not imported empty.
    [TestMethod]
    public void ValuesThatAreNotYaml_AreUnreadable()
    {
        Assert.ThrowsExactly<SourceInterfaceException>(() => Read("a: [unclosed\n"));
    }

    // Why: a value that contains itself loads as YAML, and walking it overflows the stack, which no handler can catch:
    // the Worker stops, and every run on it with it.
    [TestMethod]
    [DataRow("image: &a [*a]\n")]
    [DataRow("image: &a { nested: { again: *a } }\n")]
    [DataRow("? &a [*a]\n: 1\n")]
    public void AValueThatContainsItself_IsUnreadable(string values)
    {
        Assert.ThrowsExactly<SourceInterfaceException>(() => Read(values));
    }

    // Why: charts share values through anchors, and only a value inside itself is refused.
    [TestMethod]
    public void AValueSharedThroughAnAnchor_IsRead()
    {
        var reading = Read("""
            api: &defaults
              replicas: 2
            worker: *defaults
            """);

        CollectionAssert.AreEqual(
            new[] { """{"replicas":2}""", """{"replicas":2}""" },
            reading.Inputs.Select(input => input.Default).ToArray());
    }
}
