using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// Whether a literal satisfies the blueprint's schema for the property it fills.
/// </summary>
/// <remarks>
/// Three things are being asserted, and the last two are why this file exists. The first is that
/// real Draft 2020-12 keywords are enforced — the vocabulary a hand-rolled type comparison could
/// never cover. The second is that a property is judged <i>in the context of the document that
/// declares it</i>: a schema built from <c>$ref</c> and <c>$defs</c> is the case that breaks when a
/// property's schema is lifted out on its own, and it breaks silently.
/// <para>
/// The third is that two schemas do not contaminate each other. The first attempt at this embedded
/// the document under a fixed <c>$id</c> and pointed a <c>$ref</c> into it, which is the textbook
/// technique and was wrong here: the library registers every <c>$id</c> process-wide, so the second
/// blueprint evaluated resolved to the first one's document and every check after the first
/// silently passed. Several tests below only fail if that comes back.
/// </remarks>
[TestClass]
public class InputTypeCheckTests
{
    private const string Schema =
        """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "properties": {
            "replicas":  { "type": "integer", "minimum": 1, "maximum": 50 },
            "sizeClass": { "enum": ["small", "medium", "large"] },
            "name":      { "type": "string", "pattern": "^[a-z][a-z0-9-]*$" },
            "ingress": {
              "type": "object",
              "properties": {
                "host":    { "type": "string", "minLength": 3 },
                "enabled": { "type": "boolean" }
              },
              "required": ["host"]
            },
            "ports": { "type": "array", "items": { "$ref": "#/$defs/port" } }
          },
          "$defs": {
            "port": {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "port": { "type": "integer", "minimum": 1, "maximum": 65535 }
              },
              "required": ["name", "port"]
            }
          }
        }
        """;

    private static string? Explain(string name, string literal) =>
        InputTypeCheck.Explain(Schema, name, literal);

    // ── The vocabulary a partial check could not reach ──

    [TestMethod]
    public void Explain_ValueSatisfyingTheSchema_SaysNothing()
    {
        Assert.IsNull(Explain("replicas", "3"));
        Assert.IsNull(Explain("sizeClass", "\"medium\""));
        Assert.IsNull(Explain("name", "\"checkout-api\""));
    }

    [TestMethod]
    public void Explain_WrongType_IsReported() =>
        Assert.IsNotNull(Explain("replicas", "\"three\""));

    // Why: the keywords that decide most real mistakes, and the ones a type comparison cannot see.
    [TestMethod]
    [DataRow("replicas", "0", "minimum")]
    [DataRow("replicas", "500", "maximum")]
    [DataRow("name", "\"Checkout_API\"", "pattern")]
    [DataRow("sizeClass", "\"enormous\"", "enum")]
    public void Explain_ConstraintViolation_IsReported(string name, string literal, string because)
    {
        // Given / When
        var explanation = Explain(name, literal);

        // Then
        Assert.IsNotNull(explanation, $"{literal} should have failed on {because}");
    }

    // Why: a required member missing from a nested object is invisible to anything that only
    // compares the top-level type.
    [TestMethod]
    public void Explain_ObjectMissingARequiredMember_IsReported() =>
        Assert.IsNotNull(Explain("ingress", """{"enabled": true}"""));

    [TestMethod]
    public void Explain_ValidNestedObject_SaysNothing() =>
        Assert.IsNull(Explain("ingress", """{"host": "checkout.example.com", "enabled": true}"""));

    // ── The document context ──

    // Why: the reason the whole schema is evaluated rather than the property's slice of it. Lifted
    // out on its own, `{"items": {"$ref": "#/$defs/port"}}` refers to nothing.
    [TestMethod]
    public void Explain_ArrayWhoseItemsAreDefinedByARef_IsStillChecked()
    {
        // Given / When
        var valid = Explain("ports", """[{"name": "http", "port": 8080}]""");
        var missingMember = Explain("ports", """[{"name": "http"}]""");
        var outOfRange = Explain("ports", """[{"name": "http", "port": 99999}]""");

        // Then
        Assert.IsNull(valid);
        Assert.IsNotNull(missingMember, "a $ref'd definition's `required` must still bind");
        Assert.IsNotNull(outOfRange, "a $ref'd definition's `maximum` must still bind");
    }

    // ── Addressing a member directly ──

    [TestMethod]
    public void Explain_DottedName_ChecksTheMemberRatherThanTheProperty()
    {
        Assert.IsNull(Explain("ingress.host", "\"checkout.example.com\""));
        Assert.IsNotNull(Explain("ingress.host", "12"));
        Assert.IsNotNull(Explain("ingress.host", "\"ab\""), "minLength must bind on the member");
    }

    // ── Silent where it cannot judge ──

    // Why: being incomplete is acceptable; being confidently wrong about a valid document is not,
    // because the second teaches people to work around the check.
    [TestMethod]
    [DataRow("notAProperty", "1")]
    [DataRow("ingress.unknownMember", "1")]
    public void Explain_PathTheSchemaDoesNotDescribe_SaysNothing(string name, string literal) =>
        Assert.IsNull(Explain(name, literal), "additionalProperties is open by default");

    [TestMethod]
    public void Explain_UnusableSchema_SaysNothing()
    {
        Assert.IsNull(InputTypeCheck.Explain((string?)null, "replicas", "3"));
        Assert.IsNull(InputTypeCheck.Explain("{ not json", "replicas", "3"));
        Assert.IsNull(InputTypeCheck.Explain("[]", "replicas", "3"));
    }

    // Why: the provenance keywords are unknown to every validator, which is the whole reason they
    // are extension keywords. A schema carrying them must still evaluate normally.
    [TestMethod]
    public void Explain_SchemaCarryingProvenanceKeywords_EvaluatesNormally()
    {
        // Given
        const string annotated =
            """
            {
              "type": "object",
              "properties": {
                "replicas": {
                  "type": "integer",
                  "minimum": 1,
                  "x-lembos-value": { "provider": "spec" }
                }
              }
            }
            """;

        // When / Then
        Assert.IsNull(InputTypeCheck.Explain(annotated, "replicas", "2"));
        Assert.IsNotNull(
            InputTypeCheck.Explain(annotated, "replicas", "0"),
            "an unknown keyword must not cost the property its other constraints");
    }

    // Why: the worst failure this check can have, and it was real. With no $schema the validator
    // has no vocabulary to judge by, and it answers an unrecognised keyword by constraining
    // nothing — so a property carrying x-lembos-value accepted every literal. Silent, and worse
    // the more a blueprint adopts provenance.
    [TestMethod]
    public void Explain_AnnotatedSchemaThatDeclaresNoDialect_IsStillChecked()
    {
        // Given a schema with no "$schema", carrying a provenance keyword
        const string undeclared =
            """
            {
              "type": "object",
              "properties": {
                "sizeClass": {
                  "enum": ["small", "large"],
                  "x-lembos-value": { "provider": "spec" }
                }
              }
            }
            """;

        // When / Then
        Assert.IsNull(InputTypeCheck.Explain(undeclared, "sizeClass", "\"small\""));
        Assert.IsNotNull(InputTypeCheck.Explain(undeclared, "sizeClass", "\"enormous\""));
    }

    // Why: an author reading "the value is invalid" learns nothing. The message has to name the
    // constraint that actually failed.
    [TestMethod]
    public void Explain_Message_NamesWhatFailed()
    {
        // Given / When
        var explanation = Explain("ingress", """{"enabled": true}""");

        // Then
        Assert.IsNotNull(explanation);
        Assert.Contains("host", explanation, StringComparison.OrdinalIgnoreCase);
    }
}
