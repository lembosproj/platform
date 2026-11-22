using System.Text.Json.Nodes;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// The step between a declaration and a deployment. A spec version cannot say what
/// <c>ingress.host</c> became in one destination — by design, since the same version resolves
/// differently everywhere it runs — and this is where it finds out.
/// <para>
/// What matters most is what it refuses to be: substitution over a closed vocabulary, never an
/// expression language. And that an absent value is reported rather than thrown on, so "not yet"
/// stays distinguishable from "never".
/// </para>
/// </summary>
[TestClass]
public class InputResolverTests
{
    private static ResolutionContext Context(
        IReadOnlyDictionary<string, string>? outputs = null,
        IReadOnlyDictionary<string, string>? dimensions = null,
        ArtifactIdentity? artifact = null,
        bool isResource = false) =>
        new()
        {
            Subject = new SubjectIdentity("checkout-bff", "checkout", "checkout/checkout-bff", isResource),
            Environment = new EnvironmentIdentity("prod", "northwind", "northwind/prod", "Dedicated", "prod"),
            SlotName = "eu-west",
            SlotDimensions = dimensions ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Target = new TargetIdentity("aws-prod", "aws", "kubernetes", true),
            SpecVersionTag = "1.0.1",
            Artifact = artifact ?? new ArtifactIdentity("ghcr.io/acme/bff", "v2.3.0", "sha256:abc"),
            EnvironmentOutputs = outputs ?? new Dictionary<string, string>(StringComparer.Ordinal)
        };

    private static ValueReference Reference(string written) =>
        ValueVocabulary.TryResolveReference(written, out var reference, out var error)
            ? reference
            : throw new InvalidOperationException(error);

    // ── The four shapes ──

    // Why: a literal passes through as the JSON it was written as, not as a string containing it.
    [TestMethod]
    public void ALiteral_KeepsItsJsonType()
    {
        var resolved = InputResolver.Resolve(
            [InputValue.Literal("replicas", "3"), InputValue.Literal("enabled", "true")],
            Context());

        Assert.AreEqual("""{"enabled":true,"replicas":3}""", resolved.Json);
        Assert.IsTrue(resolved.IsComplete);
    }

    // Why: the context is what makes one version render differently per destination, and it is the
    // half a spec version deliberately cannot state.
    [TestMethod]
    public void AContextReference_ReadsTheEnvironmentItIsResolvingIn()
    {
        var resolved = InputResolver.Resolve(
            [
                InputValue.From("stage", Reference("environment.stage")),
                InputValue.From("slot", Reference("environment.slot.name"))
            ],
            Context());

        Assert.AreEqual("""{"slot":"eu-west","stage":"prod"}""", resolved.Json);
    }

    // Why: an environment's outputs carry typed data — a port is a number, not the text of one — so
    // they are parsed rather than quoted.
    [TestMethod]
    public void AnEnvironmentOutput_KeepsTheTypeTheEnvironmentPublished()
    {
        var resolved = InputResolver.Resolve(
            [InputValue.From("port", Reference("environment.outputs.dbPort"))],
            Context(outputs: new Dictionary<string, string>(StringComparer.Ordinal) { ["dbPort"] = "5432" }));

        Assert.AreEqual("""{"port":5432}""", resolved.Json);
    }

    // Why: interpolation is textual, so a hole holding a number contributes its text and the result is
    // still a string. A template that produced a number when it happened to contain only one would
    // make a parameter's type depend on the data flowing through it.
    [TestMethod]
    public void ATemplate_AlwaysRendersToAString()
    {
        var resolved = InputResolver.Resolve(
            [InputValue.FromTemplate("host", "{{ environment.name }}.example.com")],
            Context());

        Assert.AreEqual("""{"host":"prod.example.com"}""", resolved.Json);
    }

    // Why: a derivation exists because a collection needs iteration to reach, and adding loops to the vocabulary to
    // fetch one key would buy an expression language to avoid a list. Dimensions stay strings: they are open labels.
    [TestMethod]
    public void TheSlotDimensionsDerivation_ProjectsTheDimensionsWhole()
    {
        var resolved = InputResolver.Resolve(
            [InputValue.FromDerivation("labels", "slotDimensions")],
            Context(dimensions: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["region"] = "eu-west-1",
                ["tier"] = "2"
            }));

        Assert.AreEqual("""{"labels":{"region":"eu-west-1","tier":"2"}}""", resolved.Json);
    }

    // ── Assembly ──

    // Why: a name may be a dotted path into an object-typed parameter, so an author fills one member
    // without restating the rest of it.
    [TestMethod]
    public void ADottedName_FillsOneMemberOfAnObject()
    {
        var resolved = InputResolver.Resolve(
            [
                InputValue.Literal("ingress.enabled", "true"),
                InputValue.Literal("ingress.host", "\"a.example.com\""),
                InputValue.Literal("replicas", "2")
            ],
            Context());

        Assert.AreEqual(
            """{"ingress":{"enabled":true,"host":"a.example.com"},"replicas":2}""",
            resolved.Json);
    }

    // Why: the output is compared against an observation to decide drift, so two renderings of the
    // same values must be one string. Canonicalising here is what keeps that comparison total.
    [TestMethod]
    public void TheResultIsCanonical_SoDriftComparisonStaysAStringEquality()
    {
        var oneOrder = InputResolver.Resolve(
            [InputValue.Literal("b", "2"), InputValue.Literal("a", "1")], Context());

        var theOther = InputResolver.Resolve(
            [InputValue.Literal("a", "1"), InputValue.Literal("b", "2")], Context());

        Assert.AreEqual(oneOrder.Json, theOther.Json);
    }

    // ── What it will not do ──

    // Why: a resource that has not been provisioned has published nothing, and a component reading it
    // is waiting rather than wrong. Throwing would make "not yet" and "never" the same answer.
    [TestMethod]
    public void AnAbsentOutput_IsReportedRatherThanThrownOn()
    {
        var resolved = InputResolver.Resolve(
            [
                InputValue.Literal("replicas", "2"),
                InputValue.From("host", Reference("environment.outputs.dbHost"))
            ],
            Context());

        Assert.IsFalse(resolved.IsComplete);
        Assert.Contains("dbHost", resolved.Unresolved.Single());

        // And what could be read is still there — a half-resolved instance is more use than none.
        Assert.AreEqual("""{"replicas":2}""", resolved.Json);
    }

    // Why: an unreadable value is left out rather than written as null. A blueprint distinguishes an
    // absent parameter from one explicitly set to nothing, and inventing the second is a decision the
    // platform has no standing to make.
    [TestMethod]
    public void AnUnresolvedValue_IsOmittedRatherThanWrittenAsNull()
    {
        var resolved = InputResolver.Resolve(
            [InputValue.From("host", Reference("environment.outputs.missing"))], Context());

        Assert.AreEqual("{}", resolved.Json);
    }

    // Why: a template with an unreadable hole renders nothing rather than a string with a gap in it.
    // Half a hostname is worse than no hostname — it would deploy, and point somewhere wrong.
    [TestMethod]
    public void ATemplateWithAnUnreadableHole_RendersNothing()
    {
        var resolved = InputResolver.Resolve(
            [InputValue.FromTemplate("host", "{{ environment.outputs.missing }}.example.com")],
            Context());

        Assert.IsFalse(resolved.IsComplete);
        Assert.AreEqual("{}", resolved.Json);
    }

    // Why: exactly one subject root is readable. A component blueprint naming resource.* is
    // naming something that will not be there, and reporting it beats resolving to null.
    [TestMethod]
    public void TheWrongSubjectRoot_IsUnresolvedRatherThanEmpty()
    {
        var resolved = InputResolver.Resolve(
            [InputValue.From("who", Reference("resource.name"))],
            Context(isResource: false));

        Assert.IsFalse(resolved.IsComplete);
        Assert.AreEqual("{}", resolved.Json);
    }

    // Why: a resource has no artifact, so a blueprint reading one against a resource is reading
    // something that does not exist — not something that is empty.
    [TestMethod]
    public void AnArtifactReferenceWithNoArtifact_IsUnresolved()
    {
        var context = Context(isResource: true) with { Artifact = null };

        var resolved = InputResolver.Resolve(
            [InputValue.From("digest", Reference("artifact.digest"))], context);

        Assert.IsFalse(resolved.IsComplete);
    }

    // Why: nothing declared resolves to nothing, which is a real state rather than an empty object.
    [TestMethod]
    public void NoValues_ResolveToNothing()
    {
        var resolved = InputResolver.Resolve([], Context());

        Assert.IsNull(resolved.Json);
        Assert.IsTrue(resolved.IsComplete);
    }

    // ── What a chart ran with ──

    // Why: a run is sent only what something answered, so a value the chart took from its own default was nowhere an
    // output mapping could read it. The landing zone's postgres_cluster, mapped from values.postgres.name, resolved to
    // nothing, and every database resource reading it was sent nothing in its place.
    [TestMethod]
    public void WhatAChartRanWith_IsWhatItWasSent_OverTheDefaultsItsLevelDeclares()
    {
        // Given
        (string, string?)[] defaults =
        [
            ("postgres", """{"name":"postgres","instances":1,"storage":"1Gi"}"""),
            ("redis", """{"image":"quay.io/opstree/redis:v7.2.7"}"""),
            ("stage", "\"dev\""),
            ("quota", null)
        ];

        // When
        var values = JsonNode.Parse(InputResolver.LaidOverDefaults(
            """{"postgres":{"instances":3},"stage":"prod","dimensions":{"region":"eu-west"}}""", defaults))!;

        // Then
        Assert.AreEqual("postgres", values["postgres"]!["name"]!.GetValue<string>());
        Assert.AreEqual(3, values["postgres"]!["instances"]!.GetValue<int>());
        Assert.AreEqual("1Gi", values["postgres"]!["storage"]!.GetValue<string>());
        Assert.AreEqual("quay.io/opstree/redis:v7.2.7", values["redis"]!["image"]!.GetValue<string>());
        Assert.AreEqual("prod", values["stage"]!.GetValue<string>());
        Assert.AreEqual("eu-west", values["dimensions"]!["region"]!.GetValue<string>());
        Assert.IsNull(values["quota"]);
    }

    // Why: Helm replaces a list it is given rather than merging it into its own; read item by item, a run sent one port
    // would report the chart's second as installed.
    [TestMethod]
    public void AListSent_ReplacesTheDefaultList()
    {
        var values = JsonNode.Parse(InputResolver.LaidOverDefaults(
            """{"ports":[{"name":"http","port":8080}]}""",
            [("ports", """[{"name":"http","port":80},{"name":"metrics","port":9090}]""")]))!;

        Assert.AreEqual(1, values["ports"]!.AsArray().Count);
        Assert.AreEqual(8080, values["ports"]![0]!["port"]!.GetValue<int>());
    }
}
