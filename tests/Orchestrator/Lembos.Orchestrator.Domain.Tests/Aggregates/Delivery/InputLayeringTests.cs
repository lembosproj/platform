using System.Text.Json.Nodes;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// A layer of a spec version's inputs over the layers above it, input by input, as its rules say — and the paths that
/// let one part of a list item be answered on its own.
/// </summary>
[TestClass]
public class InputLayeringTests
{
    private const string Ports = """[{"name":"http","port":8080},{"name":"metrics","port":9090}]""";

    private static ResolutionContext Context() =>
        new()
        {
            Subject = new SubjectIdentity("cart-service", "checkout", "checkout/cart-service", false),
            Environment = new EnvironmentIdentity("prod", "northwind", "northwind/prod", "Dedicated", "prod"),
            SlotName = "eu-west",
            SlotDimensions = new Dictionary<string, string>(StringComparer.Ordinal),
            Target = new TargetIdentity("aws-prod", "aws", "kubernetes", true),
            SpecVersionTag = "1.0.1",
            Artifact = new ArtifactIdentity("ghcr.io/acme/cart", "v1", "sha256:abc"),
            EnvironmentOutputs = new Dictionary<string, string>(StringComparer.Ordinal) { ["adminPort"] = "9443" }
        };

    private static string Resolved(IReadOnlyList<InputValue> values) => InputResolver.Resolve(values, Context()).Json ?? "{}";

    private static JsonNode? Read(IReadOnlyList<InputValue> values, string name) =>
        JsonNode.Parse(Resolved(values))?[name];

    // ── No rule ──

    // Why: a layer without rules must read exactly as layers did before rules existed — a list replaced, an object's
    // members set one by one — or every saved draft would change meaning the day rules shipped.
    [TestMethod]
    public void WithoutARule_AListIsReplaced_AndAMemberLiesOverItsObject()
    {
        // Given
        IReadOnlyList<InputValue> common = [InputValue.Literal("ports", Ports), InputValue.Literal("image.pullPolicy", "\"Always\"")];

        // When
        var values = InputLayering.Over(common,
            [InputValue.Literal("ports", """[{"name":"admin","port":9443}]"""), InputValue.Literal("image.tag", "\"v2\"")], []);

        // Then
        Assert.AreEqual("""[{"name":"admin","port":9443}]""", Read(values, "ports")!.ToJsonString());
        Assert.AreEqual("""{"pullPolicy":"Always","tag":"v2"}""", Read(values, "image")!.ToJsonString());
    }

    // ── Override ──

    // Why: override means what the layer leaves out is the blueprint's, not the layer above's — a member set above
    // surviving would make "override" a merge in disguise.
    [TestMethod]
    public void Override_DropsEverythingAboveForThatInput()
    {
        // Given
        IReadOnlyList<InputValue> common = [InputValue.Literal("image.pullPolicy", "\"Always\""), InputValue.Literal("image.tag", "\"v1\"")];

        // When
        var values = InputLayering.Over(common, [InputValue.Literal("image.tag", "\"v2\"")], [InputMergeRule.Override("image")]);

        // Then
        Assert.AreEqual("""{"tag":"v2"}""", Read(values, "image")!.ToJsonString());
    }

    // Why: a layer may override an input to say nothing of it at all — the blueprint's default stands there again.
    [TestMethod]
    public void Override_WithNothingWritten_LeavesTheInputToTheBlueprint()
    {
        var values = InputLayering.Over([InputValue.Literal("ports", Ports)], [], [InputMergeRule.Override("ports")]);

        Assert.IsEmpty(values);
    }

    // ── Merge ──

    // Why: merging a list of objects by its key is the point of the rule — one slot changes one port and adds another
    // without restating the list.
    [TestMethod]
    public void Merge_ByKey_LaysAMatchedItemOver_AndAppendsTheRest()
    {
        // When
        var values = InputLayering.Over(
            [InputValue.Literal("ports", Ports)],
            [InputValue.Literal("ports", """[{"name":"http","port":8081},{"name":"admin","port":9443}]""")],
            [InputMergeRule.Merge("ports", "name")]);

        // Then
        Assert.AreEqual(
            """[{"name":"http","port":8081},{"name":"metrics","port":9090},{"name":"admin","port":9443}]""",
            Read(values, "ports")!.ToJsonString());
    }

    // Why: an item's part answered on its own moves with its item — left at its old index it would land in whichever
    // item the merge put there.
    [TestMethod]
    public void Merge_MovesAnItemsOwnPartsWithIt()
    {
        // When
        var values = InputLayering.Over(
            [InputValue.Literal("ports", Ports)],
            [
                InputValue.Literal("ports", """[{"name":"admin"}]"""),
                InputValue.From("ports[0].port", ValueVocabulary.TryResolveReference("environment.outputs.adminPort", out var reference, out _) ? reference : null!)
            ],
            [InputMergeRule.Merge("ports", "name")]);

        // Then
        Assert.Contains(value => value.Name == "ports[2].port", values);
        Assert.AreEqual("""{"name":"admin","port":9443}""", Read(values, "ports")![2]!.ToJsonString());
    }

    // Why: a part of an item answered above gives way when the item merged over it says something there; otherwise
    // the reference above would be placed after the literal and win.
    [TestMethod]
    public void Merge_APartWrittenBelow_ReplacesThatPartAnsweredAbove()
    {
        // Given
        IReadOnlyList<InputValue> common =
        [
            InputValue.Literal("ports", """[{"name":"admin"}]"""),
            InputValue.From("ports[0].port", ValueVocabulary.TryResolveReference("environment.outputs.adminPort", out var reference, out _) ? reference : null!)
        ];

        // When
        var values = InputLayering.Over(common, [InputValue.Literal("ports", """[{"name":"admin","port":10443}]""")],
            [InputMergeRule.Merge("ports", "name")]);

        // Then
        Assert.AreEqual("""[{"name":"admin","port":10443}]""", Read(values, "ports")!.ToJsonString());
    }

    // Why: a list of plain values merged adds what is not there yet; the same value twice would be a duplicate entry
    // in whatever the module renders from it.
    [TestMethod]
    public void Merge_APlainList_AddsOnlyWhatIsMissing()
    {
        var values = InputLayering.Over(
            [InputValue.Literal("hosts", """["a.example.com"]""")],
            [InputValue.Literal("hosts", """["a.example.com","b.example.com"]""")],
            [InputMergeRule.Merge("hosts")]);

        Assert.AreEqual("""["a.example.com","b.example.com"]""", Read(values, "hosts")!.ToJsonString());
    }

    // Why: an object written whole and merged is laid member by member over the one above, not swapped for it.
    [TestMethod]
    public void Merge_AnObjectWrittenWhole_LiesMemberByMemberOverTheOneAbove()
    {
        var values = InputLayering.Over(
            [InputValue.Literal("annotations", """{"team":"checkout","tier":"1"}""")],
            [InputValue.Literal("annotations", """{"tier":"2"}""")],
            [InputMergeRule.Merge("annotations")]);

        Assert.AreEqual("""{"team":"checkout","tier":"2"}""", Read(values, "annotations")!.ToJsonString());
    }

    // ── Rules ──

    // Why: a key on an override would read as though it matched something — it is refused rather than ignored.
    [TestMethod]
    public void ARule_Overriding_TakesNoKey() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new InputMergeRule("ports", InputMergeMode.Override, "name"));

    // Why: a list item is matched by its list's key; a rule of its own would be a second way to say which item is which.
    [TestMethod]
    public void ARule_NamesAnInputOrAProperty_NeverAListItem() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => InputMergeRule.Merge("ports[0]"));

    // ── Paths ──

    // Why: one part of one list item answered on its own needs a name that says which item — and the resolver must
    // put it there, not beside the list.
    [TestMethod]
    public void APathIntoAListItem_IsPlacedInThatItem()
    {
        var values = new List<InputValue>
        {
            InputValue.Literal("ports[1].port", "9091"),
            InputValue.Literal("ports", Ports)
        };

        Assert.AreEqual(
            """[{"name":"http","port":8080},{"name":"metrics","port":9091}]""",
            Read(values, "ports")!.ToJsonString());
        Assert.AreEqual("ports", ValuePath.Root("ports[1].port"));
        Assert.AreEqual("[1].port", ValuePath.MemberPath("ports[1].port"));
        Assert.AreEqual((1, "port"), ValuePath.ItemOf("ports[1].port", "ports"));
    }

    // ── Property rules ──

    // Why: a collection nested in an object is the case a rule per input could not reach — a slot adding one
    // annotation had to restate them all, or replace the ingress whole.
    [TestMethod]
    public void APropertysOwnRule_MergesACollectionInsideAnObjectWrittenWhole()
    {
        // Given
        IReadOnlyList<InputValue> common = [InputValue.Literal("ingress", """{"enabled":true,"annotations":{"team":"checkout"}}""")];

        // When
        var merged = InputLayering.Over(common, [InputValue.Literal("ingress.annotations", """{"tier":"1"}""")],
            [InputMergeRule.Merge("ingress.annotations")]);
        var overridden = InputLayering.Over(common, [InputValue.Literal("ingress.annotations", """{"tier":"1"}""")],
            [InputMergeRule.Override("ingress.annotations")]);

        // Then
        Assert.AreEqual("""{"annotations":{"team":"checkout","tier":"1"},"enabled":true}""", Read(merged, "ingress")!.ToJsonString());
        Assert.AreEqual("""{"annotations":{"tier":"1"},"enabled":true}""", Read(overridden, "ingress")!.ToJsonString());
    }

    // ── What a layer keeps ──

    // Why: a layer that repeats what it inherits pins today's answer — when the layer above changes, the repeated value
    // would not follow it. The server keeps only the differences, whoever writes the layer.
    [TestMethod]
    public void ALayer_KeepsOnlyWhatDiffersFromAbove()
    {
        // Given
        IReadOnlyList<InputValue> common =
        [
            InputValue.Literal("replicas", "2"),
            InputValue.Literal("image.pullPolicy", "\"Always\""),
            InputValue.Literal("ports", Ports)
        ];

        // When
        var (values, rules) = InputLayering.Differences(common,
        [
            InputValue.Literal("replicas", "2"),
            InputValue.Literal("image.pullPolicy", "\"IfNotPresent\""),
            InputValue.Literal("ports", """[{"name":"http","port":8080},{"name":"metrics","port":9091},{"name":"admin","port":9443}]""")
        ], [InputMergeRule.Merge("ports", "name")]);

        // Then
        Assert.AreSequenceEqual(["ports", "image.pullPolicy"], values.Select(value => value.Name).ToList());
        Assert.AreEqual(new LiteralExpression("""[{"name":"metrics","port":9091},{"name":"admin","port":9443}]"""), values[0].Expression);
        Assert.HasCount(1, rules);
    }

    // Why: a list overridden with exactly the list above says nothing; kept, the override would stop it following the
    // layer above, and a merge that changes nothing takes its rule with it.
    [TestMethod]
    public void AnOverrideRepeatingWhatIsAbove_IsKeptAsNothing()
    {
        IReadOnlyList<InputValue> common = [InputValue.Literal("ports", Ports)];

        var overridden = InputLayering.Differences(common, [InputValue.Literal("ports", Ports)], [InputMergeRule.Override("ports")]);
        var merged = InputLayering.Differences(common, [InputValue.Literal("ports", """[{"name":"http"}]""")], [InputMergeRule.Merge("ports", "name")]);

        Assert.IsEmpty(overridden.Values);
        Assert.IsEmpty(overridden.Rules);
        Assert.IsEmpty(merged.Values);
        Assert.IsEmpty(merged.Rules);
    }

    // Why: two secrets compared as the same value whatever their vault paths, so a layer pointing a secret at
    // production's vault path was dropped as a repeat of the one above, and production read the staging secret.
    [TestMethod]
    public void ASecretAtAnotherVaultPath_IsKept_AndTheSamePath_IsARepeat()
    {
        // Given
        IReadOnlyList<InputValue> common = [InputValue.FromSecret("dbPassword", new SecretReference("kv/staging/db", "password", null))];

        // When
        var moved = InputLayering.Differences(common,
            [InputValue.FromSecret("dbPassword", new SecretReference("kv/production/db", "password", null))], []);
        var repeated = InputLayering.Differences(common,
            [InputValue.FromSecret("dbPassword", new SecretReference("kv/staging/db", "password", null))], []);

        // Then
        Assert.AreEqual("kv/production/db", (moved.Values.Single().Expression as SecretExpression)?.Secret.VaultPath);
        Assert.IsEmpty(repeated.Values);
    }
}
