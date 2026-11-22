using Lembos.Portal.Components.Shared.Graphs;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Where each node and box of a workflow's graph is drawn: the server says what is in the graph, and this only places it.
/// </summary>
[TestClass]
public class WorkflowGraphLayoutTests
{
    // Why: a node drawn before a node it waits for reads as the work going backwards. Placed by the longest path to it, a
    // slot that waits for two others is drawn after both, even when one of them is reached sooner.
    [TestMethod]
    public void ANode_IsDrawnAfterEveryNodeItWaitsFor()
    {
        // Given: a provision, its gate, the foundation, and three slots, the last after the other two.
        GraphNode[] nodes =
        [
            Node("start"), Node("gate"), Node("foundation"), Node("eu"), Node("us"), Node("global")
        ];
        GraphEdge[] edges =
        [
            new("start", "gate"), new("gate", "foundation"), new("foundation", "eu"), new("foundation", "us"),
            new("eu", "global"), new("us", "global"), new("gate", "global")
        ];

        // When
        var columns = WorkflowGraphLayout.Of(nodes, edges, []);

        // Then
        Assert.AreSequenceEqual(
            ["start", "gate", "foundation", "eu us", "global"],
            [.. columns.Select(column => string.Join(" ", column.Items.Cast<GraphNodeItem>().Select(item => item.Node.Key)))]);
    }

    // Why: a release is read as its stages left to right, each environment of a stage above the next, and inside each
    // environment its entry gate, its slots and its exit gate. A box placed by its last node, or a node outside its box,
    // would draw an environment's slots beside the next stage.
    [TestMethod]
    public void AReleasesBoxes_TakeTheColumnOfTheirFirstNode_AndLayOutWhatTheyHold()
    {
        // Given
        GraphNode[] nodes =
        [
            Node("start"),
            Node("enter-dev", box: "env-dev"), Node("dev/a", box: "env-dev"), Node("exit-dev", box: "env-dev"),
            Node("enter-eu", box: "env-eu"), Node("eu/a", box: "env-eu"), Node("eu/b", box: "env-eu"), Node("exit-eu", box: "env-eu"),
            Node("enter-us", box: "env-us"), Node("us/a", box: "env-us"), Node("exit-us", box: "env-us")
        ];
        GraphEdge[] edges =
        [
            new("start", "enter-dev"), new("enter-dev", "dev/a"), new("dev/a", "exit-dev"),
            new("exit-dev", "enter-eu"), new("enter-eu", "eu/a"), new("eu/a", "eu/b"), new("eu/b", "exit-eu"),
            new("exit-dev", "enter-us"), new("enter-us", "us/a"), new("us/a", "exit-us")
        ];
        GraphBox[] boxes =
        [
            new("stage-development", "Development", null, null),
            new("env-dev", "dev", null, "stage-development"),
            new("stage-production", "Production", null, null),
            new("env-eu", "prod-eu", null, "stage-production"),
            new("env-us", "prod-us", null, "stage-production")
        ];

        // When
        var columns = WorkflowGraphLayout.Of(nodes, edges, boxes);

        // Then: the start, then each stage.
        Assert.HasCount(3, columns);
        Assert.AreEqual("start", Assert.IsInstanceOfType<GraphNodeItem>(columns[0].Items.Single()).Node.Key);
        var production = Assert.IsInstanceOfType<GraphBoxItem>(columns[2].Items.Single());
        Assert.AreEqual("Production", production.Box.Title);

        // Its environments one above the other, in one column.
        var environments = production.Columns.Single().Items.Cast<GraphBoxItem>().ToList();
        Assert.AreSequenceEqual(["prod-eu", "prod-us"], [.. environments.Select(environment => environment.Box.Title)]);

        // And each environment's gates and slots left to right.
        Assert.AreSequenceEqual(
            ["enter-eu", "eu/a", "eu/b", "exit-eu"],
            [.. environments[0].Columns.Select(column => Assert.IsInstanceOfType<GraphNodeItem>(column.Items.Single()).Node.Key)]);
    }

    // Why: a preview's levels each plan on their own, joined by no line. Stacked in the first column they read as work done
    // together after something; side by side, left to right, they read as what they are.
    [TestMethod]
    public void NodesNothingJoins_AreDrawnSideBySide_WhileNodesAGateJoins_StayTogether()
    {
        // Given: a preview's two levels in an environment's box, and a release's two slots after their gate.
        GraphBox[] boxes = [new("env", "northwind/sandbox", null, null), new("release", "northwind/prod", null, null)];

        // When
        var preview = WorkflowGraphLayout.Of([Node("foundation", box: "env"), Node("default", box: "env")], [], [boxes[0]]);
        var release = WorkflowGraphLayout.Of(
            [Node("enter", box: "release"), Node("eu", box: "release"), Node("us", box: "release")],
            [new("enter", "eu"), new("enter", "us")],
            [boxes[1]]);

        // Then
        var previewBox = Assert.IsInstanceOfType<GraphBoxItem>(preview.Single().Items.Single());
        Assert.AreSequenceEqual(
            ["foundation", "default"],
            [.. previewBox.Columns.Select(column => Assert.IsInstanceOfType<GraphNodeItem>(column.Items.Single()).Node.Key)]);
        var releaseBox = Assert.IsInstanceOfType<GraphBoxItem>(release.Single().Items.Single());
        Assert.AreSequenceEqual(
            ["enter", "eu us"],
            [.. releaseBox.Columns.Select(column => string.Join(" ", column.Items.Cast<GraphNodeItem>().Select(item => item.Node.Key)))]);
    }

    // Why: the graph comes from the server, and a node naming a box it did not send, or an edge to a node it did not
    // send, must not take the drawing down: the node is drawn where it would be without the box.
    [TestMethod]
    public void ANodeInABoxTheGraphDoesNotHave_IsDrawnOnItsOwn()
    {
        // Given / When
        var columns = WorkflowGraphLayout.Of(
            [Node("start"), Node("gate", box: "nowhere")],
            [new("start", "gate"), new("gate", "missing")],
            []);

        // Then
        Assert.AreSequenceEqual(
            ["start", "gate"],
            [.. columns.Select(column => Assert.IsInstanceOfType<GraphNodeItem>(column.Items.Single()).Node.Key)]);
    }

    // Why: a slot waits for its gate, its foundation and the slots before it. A line for each ran behind the cards in
    // between, and the gate's arrow, green once the gate passed, landed on a slot that had not started.
    [TestMethod]
    public void AnEdgeALongerPathAlreadyJoins_IsNotDrawn()
    {
        // Given
        GraphEdge[] edges =
        [
            new("gate", "foundation"), new("gate", "eu-west"), new("foundation", "eu-west"),
            new("gate", "eu-north"), new("foundation", "eu-north"), new("eu-west", "eu-north")
        ];

        // When
        var direct = WorkflowGraphLayout.Direct(edges);

        // Then
        Assert.AreSequenceEqual(
            ["gate>foundation", "foundation>eu-west", "eu-west>eu-north"],
            [.. direct.Select(edge => $"{edge.From}>{edge.To}")]);
    }

    private static GraphNode Node(string key, string? box = null) =>
        new(key, key, key == "start" ? null : key, box);
}
