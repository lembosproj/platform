using System.Text.Json.Nodes;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Whose an input is when each member names its own provider: the word an object row shows, and the part of its type
/// a spec or environment form asks for.
/// </summary>
[TestClass]
public class ProviderPresentationTests
{
    private const string Image =
        """{"type":"object","properties":{"tag":{"type":"string"},"pullPolicy":{"type":"string"},"pull":{"type":"object","properties":{"secret":{"type":"string"},"retries":{"type":"integer"}}}},"required":["tag","pullPolicy"]}""";

    // Why: an input has no provider of its own once its members name theirs. Naming one side when they are split
    // would tell an author the spec owns the image when only its pull policy is the spec's.
    [TestMethod]
    public void WhoHasToAct_IsReadOffEveryPlace()
    {
        Assert.AreEqual("User", ContractPresentation.Owner(["Spec"]));
        Assert.AreEqual("Platform", ContractPresentation.Owner(["Blueprint", "Environment"]));
        Assert.AreEqual("Combined", ContractPresentation.Owner(["Blueprint", "Spec"]));
        Assert.AreEqual("Spec", ContractPresentation.Uniform(["Spec", "Spec"]));
        Assert.IsNull(ContractPresentation.Uniform(["Blueprint", "Spec"]));
    }

    // Why: a form offering a member the blueprint answers invites a value the server refuses at publish, naming a field
    // the author was asked to fill.
    [TestMethod]
    public void ASideIsAsked_ForItsOwnMembersOnly()
    {
        // When
        var schema = JsonNode.Parse(SideSchema.For(
            Image, [("tag", null), ("pullPolicy", "Spec"), ("pull.secret", "Spec"), ("pull.retries", "Environment")], "Spec")!)!;

        // Then
        var properties = schema["properties"]!.AsObject();
        Assert.AreSequenceEqual(["pullPolicy", "pull"], properties.Select(member => member.Key).ToList(), SequenceOrder.InAnyOrder);
        Assert.AreSequenceEqual(
            ["secret"], properties["pull"]!["properties"]!.AsObject().Select(member => member.Key).ToList(), SequenceOrder.InAnyOrder);
        Assert.AreSequenceEqual(
            ["pullPolicy"], schema["required"]!.AsArray().Select(name => name!.ToString()).ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: an input bound whole is that side's whole type; pruning it would hide members the side is free to set.
    [TestMethod]
    public void AnInputBoundWhole_KeepsItsType()
    {
        Assert.AreEqual(Image, SideSchema.For(Image, [(string.Empty, "Spec")], "Spec"));
    }

    // Why: the server refuses an output source its level's tool does not take — on a module, anything but the module's
    // own. Offered anyway, "Object field" on a module's output read as a choice and was refused only on save.
    [TestMethod]
    public void AnOutputIsOffered_OnlyTheSourcesItsToolTakes()
    {
        static IEnumerable<string> Offered(bool isEnvironment, bool isHelm, string? current = null) =>
            ContractPresentation.OutputSourcesFor(isEnvironment, isHelm, current).Select(entry => entry.Source);

        CollectionAssert.AreEqual(new[] { "Own" }, Offered(isEnvironment: false, isHelm: false).ToArray());
        CollectionAssert.AreEqual(new[] { "Own", "Declared" }, Offered(isEnvironment: true, isHelm: false).ToArray());
        CollectionAssert.AreEqual(new[] { "Reference", "Template", "Secret", "Extract" }, Offered(isEnvironment: false, isHelm: true).ToArray());

        // A draft whose tool changed under it keeps showing the source its output has.
        CollectionAssert.AreEqual(new[] { "Own", "Template" }, Offered(isEnvironment: false, isHelm: false, current: "Template").ToArray());
    }
}
