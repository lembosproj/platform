using Bunit;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Delivery;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A version's placement and release path, drawn as the release that walks it.</summary>
[TestClass]
public class DeliveryDesignerTests : PortalTestContext
{
    private static readonly DesignStage[] Stages = [new("dev", 10, false), new("prod", 40, true)];

    private static readonly DesignEnvironment Sandbox =
        new(Guid.CreateVersion7(), "northwind/sandbox", "dev", 10, false, [new DesignSlot("default", [])]);

    private static readonly DesignEnvironment Prod = new(
        Guid.CreateVersion7(), "northwind/prod", "prod", 40, true,
        [new DesignSlot("eu-north", ["eu-west"]), new DesignSlot("eu-west", [])]);

    private static DeliveryDesign SandboxThenProduction()
    {
        var design = DeliveryDesign.Empty(Stages);
        design.HasPath = true;
        design.Add(Sandbox);
        design.Add(Prod);
        return design;
    }

    // Why: the path an author designs is the release it becomes, so it is drawn as that release's graph is: an
    // environment's box titled by its stage, its entry gate on the edge, a card per slot in the environment's order with
    // the tool's mark. Drawn apart, the version's sheet and the release's Activity told one path in two shapes.
    [TestMethod]
    public void AVersionsPath_IsDrawnAsTheReleaseThatWalksIt()
    {
        // When
        var cut = Render<DeliveryDesigner>(parameters => parameters
            .Add(designer => designer.Design, SandboxThenProduction())
            .Add(designer => designer.Environments, [Sandbox, Prod])
            .Add(designer => designer.Tool, "Helm"));

        // Then
        Assert.AreSequenceEqual(
            ["Development · northwind/sandbox", "Production · northwind/prod"],
            [.. cut.FindAll(".graph-box-title").Select(title => title.TextContent.Trim())]);
        Assert.HasCount(2, cut.FindAll(".wf-gate"));
        Assert.AreSequenceEqual(
            ["default", "eu-west", "eu-north"],
            [.. cut.FindAll(".wf-card .wf-card-name").Select(name => name.TextContent.Trim())]);
        Assert.IsTrue(cut.FindAll(".wf-card").All(card => card.QuerySelector(".wf-card-tile img") is not null));
        Assert.IsTrue(cut.FindAll(".wf-card .wf-card-kind").All(kind => kind.TextContent.Trim() == "deploy"));
        Assert.IsEmpty(cut.FindAll(".wf-graph-item[href]"));
    }

    // Why: the path drawn is the release made, so a stage with an order of its own is drawn in it — here eu-north, which
    // the environment orders after eu-west, goes first, and both cards are in one column only when they go together.
    [TestMethod]
    public void AStageWithItsOwnOrder_IsDrawnInIt()
    {
        // Given
        var design = SandboxThenProduction();
        design.SetRounds(design.BoxOf(Prod.Id)!, [["eu-north"], ["eu-west"]]);

        // When
        var cut = Render<DeliveryDesigner>(parameters => parameters
            .Add(designer => designer.Design, design)
            .Add(designer => designer.Environments, [Sandbox, Prod])
            .Add(designer => designer.Tool, "Helm"));

        // Then
        Assert.AreSequenceEqual(
            ["default", "eu-north", "eu-west"],
            [.. cut.FindAll(".wf-card .wf-card-name").Select(name => name.TextContent.Trim())]);
    }

    // Why: a place's values are read and set in its input layer, so the place opens it where the place is drawn: an
    // environment's box its environment's layer, a slot's card its slot's. Where it has none, a draft adds one from there,
    // and the mark on it says which it does. A place the page gives no link for, and a gate, open nothing.
    [TestMethod]
    public void APlaceOnThePath_OpensItsInputLayer_OrAddsIt()
    {
        // Given: eu-north has a layer of its own, the rest of production may add one, and sandbox's place opens nothing
        LayerLink? Link(string place) =>
            place == $"{Prod.Id}/eu-north" ? new LayerLink($"/layer/{place}", Adds: false)
            : place.StartsWith(Prod.Id.ToString(), StringComparison.Ordinal) ? new LayerLink($"/add/{place}", Adds: true)
            : null;

        // When
        var cut = Render<DeliveryDesigner>(parameters => parameters
            .Add(designer => designer.Design, SandboxThenProduction())
            .Add(designer => designer.Environments, [Sandbox, Prod])
            .Add(designer => designer.LayerLinks, place => Link(place)));

        // Then
        var cards = cut.FindAll(".wf-card");
        Assert.AreSequenceEqual(
            [null, $"/add/{Prod.Id}/eu-west", $"/layer/{Prod.Id}/eu-north"],
            [.. cards.Select(card => card.GetAttribute("href"))]);
        Assert.AreSequenceEqual(
            ["", "Add input layer for eu-west", "Input layer of eu-north"],
            [.. cards.Select(card => card.QuerySelector(".wf-card-mark title")?.TextContent ?? "")]);
        Assert.AreEqual($"/add/{Prod.Id}", cut.Find("a[aria-label='Add input layer for northwind/prod']").GetAttribute("href"));
        Assert.IsEmpty(cut.FindAll("a[aria-label$='northwind/sandbox']"));
        Assert.IsTrue(cut.FindAll(".wf-gate").All(gate => !gate.HasAttribute("href")));
    }

    // Why: what a version takes away is not part of the path every release walks: its first release takes it away, once.
    // Drawn in the path, a slot leaving read as a stage each release would pass through.
    [TestMethod]
    public void WhatTheVersionTakesAway_IsDrawnApartFromThePath_AndWhatIsKeptHasNoCard()
    {
        // Given
        var design = DeliveryDesign.Empty(Stages);
        design.HasPath = true;
        design.Add(Sandbox);
        design.Add(Prod, ["eu-west"]);
        IReadOnlyList<ISpecDepartureFields> leaving =
        [
            Departure(Prod, "eu-north", "Uninstall"),
            Departure(Prod, "eu-south", "Kept", "Its retention keeps it.")
        ];

        // When
        var cut = Render<DeliveryDesigner>(parameters => parameters
            .Add(designer => designer.Design, design)
            .Add(designer => designer.Environments, [Sandbox, Prod])
            .Add(designer => designer.Departures, leaving));

        // Then
        var graphs = cut.FindAll(".graph-frame");
        Assert.HasCount(2, graphs);
        Assert.AreSequenceEqual(["default", "eu-west"], [.. graphs[0].QuerySelectorAll(".wf-card-name").Select(name => name.TextContent.Trim())]);
        Assert.AreSequenceEqual(["eu-north"], [.. graphs[1].QuerySelectorAll(".wf-card-name").Select(name => name.TextContent.Trim())]);
        Assert.Contains("leaving", graphs[1].TextContent);
        Assert.IsEmpty(graphs[1].QuerySelectorAll(".wf-gate"));
        Assert.Contains("Its retention keeps it.", cut.Markup);
    }

    private static IEntryGateFields Gate(DesignEnvironment environment, bool asks = true, bool holds = false, string? frozen = null, params object[] policies) =>
        Stub.Of<IEntryGateFields>(new
        {
            EnvironmentId = environment.Id,
            AsksAnything = asks,
            Holds = holds,
            Frozen = frozen,
            Policies = Stub.ListFor<IEntryGateFields>(nameof(IEntryGateFields.Policies), policies)
        });

    // Why: the reason for 9j. A gate is marked only where something gates a release there, and opens what it asks; one
    // asking nothing keeps its dashed outline and opens nothing, so a mark always means something.
    [TestMethod]
    public void AnEntryGate_IsMarkedAndOpens_OnlyWhereItAsksSomething()
    {
        // Given: sandbox's gate asks nothing, production's applies one policy
        IReadOnlyList<IEntryGateFields> gates =
        [
            Gate(Sandbox, asks: false),
            Gate(Prod, policies: new { PolicyName = "lembos/into-production", Asks = (IReadOnlyList<string>)["Asks 1 person."] })
        ];

        // When
        var cut = Render<DeliveryDesigner>(parameters => parameters
            .Add(designer => designer.Design, SandboxThenProduction())
            .Add(designer => designer.Environments, [Sandbox, Prod])
            .Add(designer => designer.Gates, gates)
            .Add(designer => designer.GateLinks, id => $"/gate/{id}"));

        // Then
        var (sandbox, prod) = (cut.FindAll(".wf-gate")[0], cut.FindAll(".wf-gate")[1]);
        Assert.Contains("wf-gate-idle", sandbox.ClassName ?? "");
        Assert.IsFalse(sandbox.HasAttribute("href"));
        Assert.Contains("wf-gate-asks", prod.ClassName ?? "");
        Assert.AreEqual($"/gate/{Prod.Id}", prod.GetAttribute("href"));
        Assert.AreEqual("Entry: 1 policy", prod.GetAttribute("title"));
    }

    // Why: a freeze holds every release, whatever it carries, so it is drawn apart from a gate that only asks.
    [TestMethod]
    public void AnEntryGateThatHoldsEveryRelease_IsDrawnInTheWarningColour()
    {
        // When
        var cut = Render<DeliveryDesigner>(parameters => parameters
            .Add(designer => designer.Design, SandboxThenProduction())
            .Add(designer => designer.Environments, [Sandbox, Prod])
            .Add(designer => designer.Gates, [Gate(Prod, holds: true, frozen: "Releases into northwind/prod are frozen.")])
            .Add(designer => designer.GateLinks, id => $"/gate/{id}"));

        // Then
        var prod = cut.FindAll(".wf-gate")[1];
        Assert.Contains("wf-gate-holds", prod.ClassName ?? "");
        Assert.AreEqual("Entry: frozen", prod.GetAttribute("title"));
    }

    private static ISpecDepartureFields Departure(DesignEnvironment environment, string slot, string action, string? detail = null) =>
        Stub.Of<ISpecDepartureFields>(new
        {
            EnvironmentId = environment.Id,
            EnvironmentName = environment.Name,
            SlotName = slot,
            Action = action,
            AfterStage = true,
            Detail = detail ?? string.Empty
        });

    // Why: on a draft a stage is edited from its own box, as it was from its card; the graph alone would leave the author
    // nothing to press.
    [TestMethod]
    public void ADraftsStages_AreEditedFromTheirBoxes()
    {
        // Given
        DesignBox? edited = null;

        // When
        var cut = Render<DeliveryDesigner>(parameters => parameters
            .Add(designer => designer.Design, SandboxThenProduction())
            .Add(designer => designer.Environments, [Sandbox, Prod])
            .Add(designer => designer.EditStage, EventCallback.Factory.Create<DesignBox>(this, box => edited = box)));
        cut.Find("button[aria-label='Edit northwind/prod']").Click();

        // Then
        Assert.HasCount(2, cut.FindAll(".wf-box-acts button[aria-label^='Edit ']"));
        Assert.AreEqual(Prod.Id, edited?.EnvironmentId);
    }
}
