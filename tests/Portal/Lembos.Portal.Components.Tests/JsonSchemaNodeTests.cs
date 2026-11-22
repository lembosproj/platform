using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// How a schema someone else wrote turns into a form.
/// </summary>
/// <remarks>
/// Getting this wrong is not cosmetic. Choosing an input the schema does not permit refuses a value
/// the blueprint would have accepted, and the author has no way around it; failing to descend into an
/// object or an array hands them a JSON textarea, which is the "you must know the contract" problem
/// the schema-driven form exists to remove.
/// <para>
/// The complement to the server's own check: the orchestrator validates against the real schema with
/// a full Draft 2020-12 implementation, so being incomplete here costs a worse field rather than a
/// wrong refusal. Every fallback below is chosen on that basis.
/// </para>
/// </remarks>
[TestClass]
public class JsonSchemaNodeTests
{
    private static JsonSchemaNode Read(string schema, string? root = null) =>
        JsonSchemaNode.Parse(schema, root);

    // ── Scalars ──

    [TestMethod]
    [DataRow("""{"type":"string"}""", JsonSchemaType.Text)]
    [DataRow("""{"type":"integer"}""", JsonSchemaType.Integer)]
    [DataRow("""{"type":"number"}""", JsonSchemaType.Number)]
    [DataRow("""{"type":"boolean"}""", JsonSchemaType.Boolean)]
    public void Parse_ReadsTheInputTheTypeCallsFor(string schema, JsonSchemaType expected) =>
        Assert.AreEqual(expected, Read(schema).Type);

    // Why: a closed set is the strongest thing a schema can say about a value, and the one an author
    // most wants offered rather than typed from memory.
    [TestMethod]
    public void Parse_EnumBecomesAChoice()
    {
        // Given / When
        var node = Read("""{"type":"string","enum":["small","medium","large"]}""");

        // Then — read before `type`, so a string that is also enumerated is still a set to pick from
        Assert.AreEqual(JsonSchemaType.Choice, node.Type);
        Assert.AreSequenceEqual(["small", "medium", "large"], [.. node.Choices]);
    }

    [TestMethod]
    public void Parse_CarriesTheAuthorsOwnWordsAndDefault()
    {
        // Given / When
        var node = Read("""{"type":"string","description":"Cron expression.","default":"@daily"}""");

        // Then
        Assert.AreEqual("Cron expression.", node.Description);
        Assert.AreEqual("\"@daily\"", node.Default!.ToJsonString());
    }

    // ── Objects ──

    // Why: the whole reason this is recursive. An `ingress` block rendered as a JSON textarea puts
    // the burden of knowing the contract back on the author.
    [TestMethod]
    public void Parse_ObjectBecomesItsMembers()
    {
        // Given / When
        var node = Read(
            """
            {
              "type": "object",
              "properties": {
                "enabled": { "type": "boolean" },
                "host":    { "type": "string" }
              },
              "required": ["host"]
            }
            """);

        // Then — in the order the schema declares them, which is the order its author chose
        Assert.AreEqual(JsonSchemaType.Object, node.Type);
        Assert.AreSequenceEqual(
            ["enabled", "host"], [.. node.Properties.Select(member => member.Key)]);

        Assert.AreEqual(JsonSchemaType.Boolean, node.Properties[0].Value.Type);
        Assert.IsTrue(node.IsRequired("host"));
        Assert.IsFalse(node.IsRequired("enabled"));
    }

    // Why: `config`, `tags` and `annotations` are maps whose keys the author invents — entered an entry at a time,
    // each value as the map's value type asks, rather than typed out as a JSON object.
    [TestMethod]
    public void Parse_ObjectWithNoDeclaredMembers_IsAMap()
    {
        var typed = Read("""{"type":"object","additionalProperties":{"type":"string"}}""");
        var untyped = Read("""{"type":"object"}""");

        Assert.AreEqual(JsonSchemaType.Map, typed.Type);
        Assert.AreEqual(JsonSchemaType.Text, typed.Items!.Type);
        Assert.AreEqual(JsonSchemaType.Map, untyped.Type);
        Assert.IsNull(untyped.Items);
    }

    // Why: an object that names its members takes those — offering other keys where the type does not say so
    // offered values a module drops — and takes others only where its schema opens it.
    [TestMethod]
    public void Parse_AnObjectsOtherKeys_AreOfferedOnlyWhereTheSchemaOpensThem()
    {
        Assert.IsFalse(Read("""{"type":"object","properties":{"a":{"type":"string"}}}""").OpenKeys);
        Assert.IsTrue(Read("""{"type":"object","properties":{"a":{"type":"string"}},"additionalProperties":true}""").OpenKeys);

        var typed = Read("""{"type":"object","properties":{"a":{"type":"string"}},"additionalProperties":{"type":"integer"}}""");
        Assert.IsTrue(typed.OpenKeys);
        Assert.AreEqual(JsonSchemaType.Integer, typed.ExtraKeys!.Type);
    }

    // Why: a set refuses an item twice and a module's validation blocks refuse what they say — both read from the
    // schema so the editors can say so before the server or a plan does.
    [TestMethod]
    public void Parse_ASet_AndTheModulesChecks_AreRead()
    {
        Assert.IsTrue(Read("""{"type":"array","items":{"type":"string"},"uniqueItems":true}""").Unique);
        Assert.AreSequenceEqual(
            ["Must be a valid CIDR block."],
            Read("""{"type":"string","x-lembos-validations":["Must be a valid CIDR block."]}""").Checks.ToList());
    }

    // ── Arrays ──

    [TestMethod]
    public void Parse_ArrayCarriesItsElementShape()
    {
        // Given / When
        var node = Read(
            """
            {
              "type": "array",
              "items": {
                "type": "object",
                "properties": { "name": { "type": "string" }, "port": { "type": "integer" } }
              }
            }
            """);

        // Then
        Assert.AreEqual(JsonSchemaType.Array, node.Type);
        Assert.AreEqual(JsonSchemaType.Object, node.Items!.Type);
        Assert.HasCount(2, node.Items.Properties);
    }

    // Why: the ordinary way to write a repeated element is to define it once and reference it. A
    // property lifted out of its document refers to nothing, so the document has to come with it.
    [TestMethod]
    public void Parse_ResolvesARefAgainstTheDocumentItCameFrom()
    {
        // Given
        const string document =
            """
            {
              "type": "object",
              "properties": {
                "ports": { "type": "array", "items": { "$ref": "#/$defs/port" } }
              },
              "$defs": {
                "port": {
                  "type": "object",
                  "properties": { "name": { "type": "string" }, "port": { "type": "integer" } },
                  "required": ["name"]
                }
              }
            }
            """;

        // When the ports property is read on its own, with the document available
        var node = Read("""{ "type": "array", "items": { "$ref": "#/$defs/port" } }""", document);

        // Then
        Assert.AreEqual(JsonSchemaType.Array, node.Type);
        Assert.AreEqual(JsonSchemaType.Object, node.Items!.Type);
        Assert.IsTrue(node.Items.IsRequired("name"));
    }

    // Why: without the document there is nothing to resolve against, and inventing a shape would be
    // worse than admitting it.
    [TestMethod]
    public void Parse_RefWithNoDocument_StaysRawJson() =>
        Assert.AreEqual(
            JsonSchemaType.Unknown,
            Read("""{ "type": "array", "items": { "$ref": "#/$defs/port" } }""").Type);

    // ── Where it declines to guess ──

    // Why: being incomplete costs a worse field. Being wrong refuses a value the blueprint accepts,
    // and the author cannot work around it.
    [TestMethod]
    [DataRow("""{"type":["string","null"]}""", "a union is several shapes and no one input serves it")]
    [DataRow("""{"oneOf":[{"type":"string"},{"type":"integer"}]}""", "oneOf")]
    [DataRow("""{"anyOf":[{"type":"string"}]}""", "anyOf")]
    [DataRow("""{"allOf":[{"type":"string"}]}""", "allOf")]
    [DataRow("""{"if":{"type":"string"}}""", "a conditional shape is not a static form")]
    [DataRow("""{"description":"no type at all"}""", "nothing to go on")]
    [DataRow("{ not json", "unparseable")]
    [DataRow("", "absent")]
    public void Parse_WhereTheSchemaSaysTooLittle_StaysRawJson(string schema, string because) =>
        Assert.AreEqual(JsonSchemaType.Unknown, Read(schema).Type, because);

    // Why: past a few levels the nesting costs more attention than the JSON it replaces, and the raw
    // document is the kinder answer.
    [TestMethod]
    public void Parse_StopsDescendingBeforeAFormBecomesWorseThanTheJson()
    {
        // Given a schema nested four objects deep
        var node = Read(
            """
            {
              "type": "object",
              "properties": {
                "a": {
                  "type": "object",
                  "properties": {
                    "b": {
                      "type": "object",
                      "properties": {
                        "c": { "type": "object", "properties": { "d": { "type": "string" } } }
                      }
                    }
                  }
                }
              }
            }
            """);

        // Then the first three levels are fields, and the fourth is a document
        var a = node.Properties.Single().Value;
        var b = a.Properties.Single().Value;
        Assert.AreEqual(JsonSchemaType.Object, a.Type);
        Assert.AreEqual(JsonSchemaType.Object, b.Type);
        Assert.AreEqual(JsonSchemaType.Unknown, b.Properties.Single().Value.Type);
    }

    // Why: the fallback has to carry what it fell back to, or the author is handed an empty box in
    // place of the value they had.
    [TestMethod]
    public void Parse_FallbackKeepsTheSchemaAsWritten() =>
        Assert.Contains("oneOf", Read("""{"oneOf":[{"type":"string"}]}""").RawJson!);

    // ── The worked example ──

    // Why: the sample blueprint is what this was built for, and the fields it produces are what a
    // developer actually sees.
    [TestMethod]
    public void Parse_TheWebServiceIngressBlock_BecomesFields()
    {
        // Given the shape platform/helm-web-service declares for ingress
        var node = Read(
            """
            {
              "type": "object",
              "properties": {
                "enabled":     { "type": "boolean" },
                "className":   { "type": "string" },
                "host":        { "type": "string" },
                "annotations": { "type": "object", "additionalProperties": { "type": "string" } }
              }
            }
            """);

        // Then three real fields, and the map entered an entry at a time
        Assert.AreEqual(JsonSchemaType.Object, node.Type);
        Assert.AreEqual(JsonSchemaType.Boolean, node.Properties[0].Value.Type);
        Assert.AreEqual(JsonSchemaType.Text, node.Properties[1].Value.Type);
        Assert.AreEqual(JsonSchemaType.Text, node.Properties[2].Value.Type);
        Assert.AreEqual(JsonSchemaType.Map, node.Properties[3].Value.Type);
    }
}
