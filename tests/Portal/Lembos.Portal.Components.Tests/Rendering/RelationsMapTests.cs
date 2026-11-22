using System.Text.Json;
using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The relations map, drawn as a workflow's graph is: boxes, cards and labelled lines, each a link to its page.</summary>
[TestClass]
public sealed class RelationsMapTests : PortalTestContext
{
    private static readonly Guid System = Guid.CreateVersion7(), Component = Guid.CreateVersion7(),
        Blueprint = Guid.CreateVersion7(), Dependent = Guid.CreateVersion7();

    private IRenderedComponent<RelationsMap> AComponentsMap() =>
        Render<RelationsMap>(parameters => parameters.Add(map => map.Data,
            GraphBuilder.Around(Component, "checkout/cart-service", EntityTypes.Components)
                .Within(System, "checkout/checkout-experience", EntityTypes.SoftwareSystems)
                .BuiltFrom(Blueprint, "platform/helm-web-service", EntityTypes.Blueprints)
                .DependedOnBy(Dependent, "component", "DependsOn", "checkout/checkout-bff")
                .Build()));

    // Why: a map wider than its frame scrolled sideways, and its last column read as cut off, on a phone most of all.
    // The canvas stacks it where it does not fit, which only the script can measure; the map asks for that.
    [TestMethod]
    public void TheMap_AsksToBeStackedWhereItDoesNotFit()
    {
        // When
        var cut = AComponentsMap();

        // Then
        Assert.AreEqual("true", cut.Find(".flow").GetAttribute("data-flow-stacks"));
    }

    // Why: on a narrow card a name broke inside its words ("platfor m/helm -worker"), and then at a hyphen where its
    // slash would do ("ordering/orders-" over "api"); it breaks after its slash, each part whole where it fits.
    [TestMethod]
    public void AName_BreaksAfterItsSlash_EachPartWhole()
    {
        // When
        var cut = AComponentsMap();

        // Then
        var name = cut.Find($"a.map-card[data-flow-node='{Blueprint}'] .map-card-name");
        Assert.AreEqual("platform/helm-web-service", name.TextContent);
        Assert.AreSequenceEqual(["platform/", "helm-web-service"], [.. name.QuerySelectorAll(".map-name-part").Select(part => part.TextContent)]);
        Assert.HasCount(1, name.QuerySelectorAll("wbr"));
    }

    // Why: the page's own is a box when it holds something, drawn as the page's own; what it holds and what stands
    // beside it are cards, each a thing the lines meet.
    [TestMethod]
    public void ThePagesOwn_IsABoxDrawnAsTheOwn_AndTheRestAreCards()
    {
        // When
        var cut = AComponentsMap();

        // Then
        var own = cut.Find($"section.graph-box[data-flow-node='{Component}']");
        Assert.IsTrue(own.ClassList.Contains("map-own"));
        Assert.AreEqual("checkout/cart-service", own.QuerySelector(".map-box-title")!.TextContent.Trim());
        Assert.AreSequenceEqual(
            ["platform/helm-web-service", "checkout/checkout-bff"],
            [.. cut.FindAll(".map-card .map-card-name").Select(name => name.TextContent.Trim())],
            SequenceOrder.InAnyOrder);
    }

    // Why: every line says what it is; the canvas is handed each line's words with its ends.
    [TestMethod]
    public void TheLines_CarryWhatTheyMean()
    {
        // When
        var cut = AComponentsMap();

        // Then
        var lines = JsonSerializer.Deserialize<string?[][]>(cut.Find(".flow").GetAttribute("data-flow-edges")!)!;
        Assert.AreEqual("depends on", lines.Single()[3]);
        Assert.AreEqual(Dependent.ToString(), lines.Single()[0]);
    }

    // Why: the map is how a reader moves to a neighbour, as a workflow graph's nodes are: each thing links to its page,
    // and the page's own links nowhere, since it is the page they are on.
    [TestMethod]
    public void EachThing_LinksToItsPage_AndThePagesOwnLinksNowhere()
    {
        // When
        var cut = AComponentsMap();

        // Then
        Assert.AreEqual(EntityTypes.Components.HrefFor(Dependent), cut.Find($"a.map-card[data-flow-node='{Dependent}']").GetAttribute("href"));
        Assert.AreEqual(EntityTypes.Blueprints.HrefFor(Blueprint), cut.Find($"a.map-card[data-flow-node='{Blueprint}']").GetAttribute("href"));
        Assert.AreEqual(EntityTypes.SoftwareSystems.HrefFor(System), cut.Find("a.map-box-title").GetAttribute("href"));

        var own = cut.Find($"section.graph-box[data-flow-node='{Component}'] .map-box-title");
        Assert.AreEqual("span", own.TagName.ToLowerInvariant());
        Assert.AreEqual("page", own.GetAttribute("aria-current"));
    }
}
