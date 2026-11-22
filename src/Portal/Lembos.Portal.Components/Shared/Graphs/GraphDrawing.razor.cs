using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Graphs;

/// <summary>What is drawn on a box's edges, and what is drawn between them in place of all its columns.</summary>
/// <param name="Left">
/// What is drawn on its left edge: a workflow environment's entry gate, or the circle that lines enter by.
/// </param>
/// <param name="Right">What is drawn on its right edge.</param>
/// <param name="Between">The columns drawn between the edges. Null draws all of the box's own columns.</param>
/// <param name="Body">Drawn instead of any columns: an environment's groups folded into one card.</param>
public sealed record BoxSides(
    RenderFragment? Left = null,
    RenderFragment? Right = null,
    IReadOnlyList<GraphColumn>? Between = null,
    RenderFragment? Body = null);

public partial class GraphDrawing : ComponentBase
{
    /// <summary>The graph laid out: its columns, left to right.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<GraphColumn> Columns { get; set; } = [];

    /// <summary>The lines, between the nodes and boxes that carry <c>data-flow-node</c>.</summary>
    [Parameter] public IReadOnlyList<FlowEdge> Edges { get; set; } = [];

    [Parameter] public string Label { get; set; } = "Graph";

    /// <summary>Whether each line ends in an arrow, so the order reads without knowing the layout.</summary>
    [Parameter] public bool Arrows { get; set; } = true;

    /// <summary>How a node is drawn: a workflow's gate or card, or a thing in the relations map.</summary>
    [Parameter, EditorRequired] public RenderFragment<GraphNode> Node { get; set; } = null!;

    /// <summary>What a box's head holds. Without it, the head holds the box's title and caption.</summary>
    [Parameter] public RenderFragment<GraphBoxItem>? BoxHead { get; set; }

    /// <summary>
    /// What is drawn on a box's edges, and what is drawn between them. Without it, the box shows only its columns.
    /// </summary>
    [Parameter] public Func<GraphBoxItem, BoxSides?>? Sides { get; set; }

    /// <summary>
    /// The key by which a box is a node, so that lines meet it at the middle of its side. Null for a box that no line
    /// meets, such as a workflow's box, whose lines meet what is drawn on its edges.
    /// </summary>
    [Parameter] public Func<GraphBoxItem, string?>? FlowNodeOf { get; set; }

    /// <summary>Classes a box takes besides its own, such as for the page's own entity or for the one picked.</summary>
    [Parameter] public Func<GraphBoxItem, string?>? BoxClass { get; set; }

    /// <summary>
    /// Whether a box's rows wrap to the width the graph has, with its columns making room for them. A container's
    /// contents then grow down rather than off the side.
    /// </summary>
    [Parameter] public bool Wraps { get; set; }

    /// <summary>
    /// Whether its columns stack top to bottom, with the lines running down, where they would not fit side by side. The
    /// canvas is marked <c>data-stacked</c> (FlowCanvas), and the caller's styles stack them.
    /// </summary>
    [Parameter] public bool Stacks { get; set; }
}
