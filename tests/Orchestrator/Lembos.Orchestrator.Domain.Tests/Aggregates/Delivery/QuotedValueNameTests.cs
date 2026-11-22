using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// A value's name whose map key holds a dot, a bracket or a quote, as Kubernetes keys do:
/// <c>nodeSelector["kubernetes.io/os"]</c>.
/// </summary>
[TestClass]
public class QuotedValueNameTests
{
    private static readonly ResolutionContext Context = new()
    {
        Subject = new SubjectIdentity("cart-cache", "checkout", "checkout/cart-cache", true),
        Environment = new EnvironmentIdentity("dev", "northwind", "northwind/dev", "Dedicated", "dev"),
        SlotName = "eu-west",
        SlotDimensions = new Dictionary<string, string>(StringComparer.Ordinal),
        Target = new TargetIdentity("aks-try", "aks", "kubernetes", true),
        SpecVersionTag = "1.0.0",
        Artifact = null,
        EnvironmentOutputs = new Dictionary<string, string>(StringComparer.Ordinal)
    };

    // Why: a map's entry is a value of its own, named by its key. Read at its dots, nodeSelector.lembos.dev/role was
    // placed as {lembos: {"dev/role": ...}}, a node selector Kubernetes refuses (found in the AKS install test of
    // 1.0.0-rc.1).
    [TestMethod]
    public void AQuotedMapKey_IsPlacedAsOneKey()
    {
        var resolved = InputResolver.Resolve(
            [
                InputValue.Literal("nodeSelector[\"lembos.dev/role\"]", "\"cache\""),
                InputValue.Literal("nodeSelector[\"kubernetes.io/os\"]", "\"linux\"")
            ],
            Context);

        Assert.AreEqual("""{"nodeSelector":{"kubernetes.io/os":"linux","lembos.dev/role":"cache"}}""", resolved.Json);
    }

    // Why: the Portal writes names and the Orchestrator reads them; the two have to be one grammar, and a key quoted on
    // the way in has to come back as the same key.
    [TestMethod]
    [DataRow("nodeSelector", "kubernetes.io/os", "nodeSelector[\"kubernetes.io/os\"]")]
    [DataRow("ingress", "host", "ingress.host")]
    [DataRow("labels", "say \"hi\"", "labels[\"say \\\"hi\\\"\"]")]
    [DataRow("labels", "a[0]", "labels[\"a[0]\"]")]
    [DataRow("", "kubernetes.io/os", "[\"kubernetes.io/os\"]")]
    public void AMember_IsQuotedOnlyWhereItMustBe_AndReadsBackAsItself(string name, string member, string written)
    {
        Assert.AreEqual(written, ValueName.Member(name, member));
        Assert.AreEqual(member, ValueName.Parse(written)[^1].Member);
    }

    // Why: names stored before quoting must read as they always did — members at their dots, items at their indexes.
    [TestMethod]
    [DataRow("ingress.host")]
    [DataRow("ports[0].port")]
    [DataRow("matrix[1][2]")]
    [DataRow("resourceBindings[\"cart.db\"].endpoint")]
    [DataRow("[0].port")]
    public void AName_RoundTrips(string name) =>
        Assert.AreEqual(name, ValueName.Join(ValueName.Parse(name)));

    // Why: a part of a list item answered on its own is renamed when the item moves; a quoted key under it must keep
    // its brackets rather than gain a dot in front of them.
    [TestMethod]
    public void AQuotedKey_UnderAListItem_IsReadAsAMemberOfTheItem()
    {
        Assert.AreEqual((2, "[\"lembos.dev/role\"]"), ValuePath.ItemOf("pods[2][\"lembos.dev/role\"]", "pods"));
        Assert.IsTrue(ValuePath.IsUnder("nodeSelector[\"lembos.dev/role\"]", "nodeSelector"));
        Assert.AreEqual("nodeSelector", ValuePath.Root("nodeSelector[\"lembos.dev/role\"]"));
    }
}
