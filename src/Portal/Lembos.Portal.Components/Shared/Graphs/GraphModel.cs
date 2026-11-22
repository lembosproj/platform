namespace Lembos.Portal.Components.Shared.Graphs;

/// <summary>
/// One node of a graph: a workflow's group as the server names it (ADR012), or a thing in the relations map.
/// </summary>
/// <param name="GroupKey">
/// What it draws, by the key the caller looks it up by. Null for a node that draws nothing.
/// </param>
/// <param name="BoxKey">The box it is drawn inside. Null for a node drawn on its own.</param>
public sealed record GraphNode(string Key, string Label, string? GroupKey, string? BoxKey);

/// <summary>
/// One box of a graph: a release's stage or an environment inside one, or a container in the relations map.
/// </summary>
public sealed record GraphBox(string Key, string Title, string? Caption, string? ParentKey);

public sealed record GraphEdge(string From, string To);

/// <summary>
/// A graph worked out in the Portal rather than read from a workflow, such as a version's path as a release of it would
/// walk it. It is drawn the same way as a workflow's graph. Each node's group key is its own key, which its work is
/// looked up by.
/// </summary>
public sealed record GraphShape(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges, IReadOnlyList<GraphBox> Boxes);

/// <summary>What is drawn side by side in one column: nodes, and boxes holding columns or rows of their own.</summary>
public sealed record GraphColumn(IReadOnlyList<GraphItem> Items);

public abstract record GraphItem;

public sealed record GraphNodeItem(GraphNode Node) : GraphItem;

/// <summary>
/// A box, and what it holds: columns left to right, or, with <paramref name="Bands"/>, rows that wrap.
/// </summary>
/// <param name="Bands">
/// Rows, one above another, each wrapping as its box's width allows. A container's contents are shown one type at a
/// time, a row for each. Null lays out <paramref name="Columns"/> instead.
/// </param>
public sealed record GraphBoxItem(GraphBox Box, IReadOnlyList<GraphColumn> Columns, IReadOnlyList<GraphBand>? Bands = null) : GraphItem;

/// <summary>One row of a box's contents. Where <paramref name="Title"/> is set, it names what the row holds.</summary>
public sealed record GraphBand(string? Title, IReadOnlyList<GraphItem> Items);
