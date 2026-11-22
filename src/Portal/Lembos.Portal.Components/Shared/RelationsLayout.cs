using Lembos.Portal.Components.Shared.Graphs;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// A relations map, laid out to be drawn the way GraphDrawing draws a graph. What depends on the page's own is in
/// the left column. The page's own, inside its boxes, is in the middle. What it depends on is in the right column.
/// </summary>
/// <remarks>
/// <para>
/// <b>A thing that holds others is a box</b>, whatever its kind: a domain, a system, or a component that holds its
/// blueprint and the APIs it provides. A box holds its contents in rows, one per <see cref="RelationNode.Band"/>, in
/// the order the page added them. Each row wraps as the width allows.
/// </para>
/// <para>
/// <b>Sides, not depths.</b> A thing's column is the side the page put it on, not how far along the lines it is. The
/// lines all lead into the page's own or out of it, so a longest path would say nothing that a side does not.
/// </para>
/// </remarks>
public static class RelationsLayout
{
    public static IReadOnlyList<GraphColumn> Of(RelationsGraphData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var known = data.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);

        // A parent the map does not have is drawn as none, so nothing it held goes missing.
        string? ParentOf(RelationNode node) => node.Parent is { } parent && known.Contains(parent) && parent != node.Id ? parent : null;

        var children = data.Nodes
            .Where(node => ParentOf(node) is not null)
            .ToLookup(node => ParentOf(node)!, StringComparer.Ordinal);

        GraphItem ItemOf(RelationNode node, HashSet<string> drawing)
        {
            var held = children[node.Id].ToList();

            if (held.Count == 0 || !drawing.Add(node.Id))
                return new GraphNodeItem(new GraphNode(node.Id, node.Label, node.Id, ParentOf(node)));

            var bands = held
                .GroupBy(child => child.Band ?? string.Empty, StringComparer.Ordinal)
                .Select(band => new GraphBand(
                    band.Key.Length == 0 ? null : band.Key,
                    [.. band.Select(child => ItemOf(child, drawing))]))
                .ToList();

            return new GraphBoxItem(new GraphBox(node.Id, node.Label, null, ParentOf(node)), [], bands);
        }

        return
        [
            .. data.Nodes
                .Where(node => ParentOf(node) is null)
                .GroupBy(node => Math.Sign(node.Side))
                .OrderBy(side => side.Key)
                .Select(side => new GraphColumn([.. side.Select(node => ItemOf(node, new HashSet<string>(StringComparer.Ordinal)))]))
        ];
    }

    /// <summary>
    /// The lines, each labelled with what it is, by the ids that the drawing finds the nodes and boxes by.
    /// </summary>
    public static IReadOnlyList<FlowEdge> Edges(RelationsGraphData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var known = data.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);

        return
        [
            .. data.Edges
                .Where(edge => known.Contains(edge.Source) && known.Contains(edge.Target) && edge.Source != edge.Target)
                .Select(edge => new FlowEdge(edge.Source, edge.Target, Label: edge.Label))
        ];
    }
}
