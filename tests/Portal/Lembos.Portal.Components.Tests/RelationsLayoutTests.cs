using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Graphs;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// A relations map laid out as a workflow's graph is: what depends on the page's own on its left, the page's own inside
/// its boxes in the middle, what it depends on on its right; a box's contents in rows, a kind to a row.
/// </summary>
[TestClass]
public class RelationsLayoutTests
{
    private static readonly Guid Domain = Guid.CreateVersion7(), System = Guid.CreateVersion7(), Component = Guid.CreateVersion7(),
        Blueprint = Guid.CreateVersion7(), Provided = Guid.CreateVersion7(), Consumed = Guid.CreateVersion7(),
        Database = Guid.CreateVersion7(), Dependent = Guid.CreateVersion7();

    private static RelationsGraphData AComponentsMap() =>
        GraphBuilder.Around(Component, "checkout/cart-service", EntityTypes.Components)
            .Within(System, "checkout/checkout-experience", EntityTypes.SoftwareSystems)
            .Within(Domain, "checkout", EntityTypes.BusinessDomains)
            .BuiltFrom(Blueprint, "platform/helm-web-service", EntityTypes.Blueprints)
            .DependsOn(Provided, "api", "Provides", "checkout/cart-api")
            .DependsOn(Consumed, "api", "Consumes", "ordering/orders-api")
            .DependsOn(Database, "resource", "DependsOn", "checkout/cart-cache")
            .DependedOnBy(Dependent, "component", "DependsOn", "checkout/checkout-bff")
            .Build();

    private static string KeyOf(GraphItem item) => item switch
    {
        GraphBoxItem box => box.Box.Key,
        GraphNodeItem node => node.Node.Key,
        _ => throw new InvalidOperationException()
    };

    // Why: the reason for the row. A component is a box inside its system, inside its domain, holding what is part of it;
    // what depends on it stands on its left and what it uses on its right, so every line reads left to right.
    [TestMethod]
    public void AComponent_IsABoxInItsSystem_WithWhatDependsOnItLeftAndWhatItUsesRight()
    {
        // When
        var columns = RelationsLayout.Of(AComponentsMap());

        // Then
        Assert.HasCount(3, columns);
        Assert.AreSequenceEqual([Dependent.ToString()], [.. columns[0].Items.Select(KeyOf)]);
        Assert.AreSequenceEqual([Consumed.ToString(), Database.ToString()], [.. columns[2].Items.Select(KeyOf)]);

        var domain = Assert.IsInstanceOfType<GraphBoxItem>(columns[1].Items.Single());
        Assert.AreEqual(Domain.ToString(), domain.Box.Key);
        var system = Assert.IsInstanceOfType<GraphBoxItem>(domain.Bands!.Single().Items.Single());
        var component = Assert.IsInstanceOfType<GraphBoxItem>(system.Bands!.Single().Items.Single());
        Assert.AreEqual(Component.ToString(), component.Box.Key);
        Assert.IsNull(system.Bands!.Single().Title, "A box drawn around one thing names no row.");

        Assert.AreSequenceEqual([GraphBuilder.BuiltFromBand, GraphBuilder.ProvidesBand], [.. component.Bands!.Select(band => band.Title)]);
        Assert.AreSequenceEqual([Blueprint.ToString()], [.. component.Bands![0].Items.Select(KeyOf)]);
        Assert.AreSequenceEqual([Provided.ToString()], [.. component.Bands![1].Items.Select(KeyOf)]);
    }

    // Why: an unlabelled line between a component and a resource could mean anything; each says what it is, in words.
    [TestMethod]
    public void EachLine_SaysWhatItMeans()
    {
        // When
        var edges = RelationsLayout.Edges(AComponentsMap());

        // Then
        Assert.AreSequenceEqual(
            [
                (Component.ToString(), Consumed.ToString(), "consumes"),
                (Component.ToString(), Database.ToString(), "depends on"),
                (Dependent.ToString(), Component.ToString(), "depends on")
            ],
            [.. edges.Select(edge => (edge.From, edge.To, edge.Label))]);
    }

    // Why: a container's contents read a kind at a time, in rows that wrap, rather than one long run nothing groups.
    [TestMethod]
    public void AContainer_HoldsItsContentsInARowPerKind()
    {
        // Given
        var map = GraphBuilder.Around(System, "checkout/checkout-experience", EntityTypes.SoftwareSystems)
            .Within(Domain, "checkout", EntityTypes.BusinessDomains)
            .HoldingAll([Component, Dependent], EntityTypes.Components, id => id, id => id.ToString())
            .HoldingAll([Provided], EntityTypes.Apis, id => id, id => id.ToString())
            .HoldingAll([Database], EntityTypes.Resources, id => id, id => id.ToString())
            .Build();

        // When
        var columns = RelationsLayout.Of(map);

        // Then
        var domain = Assert.IsInstanceOfType<GraphBoxItem>(columns.Single().Items.Single());
        var system = Assert.IsInstanceOfType<GraphBoxItem>(domain.Bands!.Single().Items.Single());
        Assert.AreSequenceEqual(
            [EntityTypes.Components.Label, EntityTypes.Apis.Label, EntityTypes.Resources.Label],
            [.. system.Bands!.Select(band => band.Title)]);
        Assert.HasCount(2, system.Bands![0].Items);
    }

    // Why: a map that drew a box for a parent it does not have would lose what the box held.
    [TestMethod]
    public void AThingWhoseBoxIsMissing_IsDrawnOnItsOwn()
    {
        // Given
        var map = new RelationsGraphData(
            [
                new RelationNode("a", "a", "components", "", "info", IsFocus: true),
                new RelationNode("b", "b", "apis", "", "info", Parent: "gone")
            ],
            []);

        // When
        var columns = RelationsLayout.Of(map);

        // Then
        Assert.AreSequenceEqual(["a", "b"], [.. columns.Single().Items.Select(KeyOf)]);
    }
}
