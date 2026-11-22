using Lembos.Portal.Components.Shared.Graphs;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// A workflow's graph placed in columns, left to right. The server decides the nodes, edges and boxes. This class only
/// decides where each is drawn.
/// </summary>
/// <remarks>
/// A node's column is how far it is from the start. That is the longest path to it along the edges, so a node is always
/// drawn after every node it waits for. A box takes the column of the first node inside it, and lays out what it holds
/// the same way. So a release reads as its stages from left to right, each stage's environments one above another, and
/// each environment's entry gate, slots and exit gate from left to right inside it.
/// <para>
/// Sometimes nothing joins the nodes that a box or the graph holds: no edge goes into or out of any of them. A
/// preview's levels are an example, since each level plans on its own. Such nodes are drawn side by side, left to
/// right, rather than stacked in the first column. Nodes drawn one above another read as work done together after the
/// same thing, and nothing comes before these nodes.
/// </para>
/// </remarks>
public static class WorkflowGraphLayout
{
    public static IReadOnlyList<GraphColumn> Of(
        IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges, IReadOnlyList<GraphBox> boxes)
    {
        var depth = Depths(nodes, edges);
        var known = boxes.Select(box => box.Key).ToHashSet(StringComparer.Ordinal);
        var joined = edges.SelectMany(edge => new[] { edge.From, edge.To }).ToHashSet(StringComparer.Ordinal);

        // A node or a box naming a box the graph does not have is drawn where it would be without one.
        string? BoxOf(GraphNode node) => node.BoxKey is { } key && known.Contains(key) ? key : null;
        string? ParentOf(GraphBox box) => box.ParentKey is { } key && known.Contains(key) && key != box.Key ? key : null;

        int? FirstDepthIn(string boxKey, HashSet<string> seen)
        {
            if (!seen.Add(boxKey))
                return null;

            var own = nodes.Where(node => BoxOf(node) == boxKey).Select(node => (int?)depth[node.Key]);
            var inner = boxes.Where(box => ParentOf(box) == boxKey).Select(box => FirstDepthIn(box.Key, seen));

            return own.Concat(inner).Where(value => value is not null).Min();
        }

        IReadOnlyList<GraphColumn> ColumnsIn(string? container, HashSet<string> laidOut)
        {
            var items = new List<(int Depth, int Order, GraphItem Item)>();

            foreach (var (node, index) in nodes.Select((node, index) => (node, index)))
            {
                if (BoxOf(node) == container)
                    items.Add((depth[node.Key], index, new GraphNodeItem(node)));
            }

            foreach (var (box, index) in boxes.Select((box, index) => (box, index)))
            {
                if (ParentOf(box) != container || !laidOut.Add(box.Key))
                    continue;

                // An empty box is drawn last, rather than dropped: the server drew it for a reason.
                var first = FirstDepthIn(box.Key, new HashSet<string>(StringComparer.Ordinal)) ?? int.MaxValue;
                items.Add((first, nodes.Count + index, new GraphBoxItem(box, ColumnsIn(box.Key, laidOut))));
            }

            // Nodes nothing joins, and nothing else beside them: one column each, in the server's order.
            if (items.Count > 1 && items.All(item => item.Item is GraphNodeItem { Node: var node } && !joined.Contains(node.Key)))
                return [.. items.OrderBy(item => item.Order).Select(item => new GraphColumn([item.Item]))];

            return
            [
                .. items
                    .GroupBy(item => item.Depth)
                    .OrderBy(column => column.Key)
                    .Select(column => new GraphColumn([.. column.OrderBy(item => item.Order).Select(item => item.Item)]))
            ];
        }

        return ColumnsIn(null, new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>
    /// The lines worth drawing: each edge except one whose two ends a longer path already joins. A slot waits for its
    /// gate, its foundation and the slots before it. A line for each of those would run behind the cards in between,
    /// with its own arrow on the same spot, coloured by a group further back.
    /// </summary>
    public static IReadOnlyList<GraphEdge> Direct(IReadOnlyList<GraphEdge> edges)
    {
        var next = edges
            .GroupBy(edge => edge.From, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(edge => edge.To).ToList(), StringComparer.Ordinal);

        bool Reaches(string from, string to, GraphEdge skipped)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>([from]);

            while (stack.TryPop(out var key))
            {
                foreach (var after in next.GetValueOrDefault(key) ?? [])
                {
                    if (key == skipped.From && after == skipped.To)
                        continue;
                    if (after == to)
                        return true;
                    if (seen.Add(after))
                        stack.Push(after);
                }
            }

            return false;
        }

        return [.. edges.Where(edge => !Reaches(edge.From, edge.To, edge))];
    }

    /// <summary>
    /// Each node's longest distance from a node that nothing leads to. The server's graph has no cycles. If a cycle
    /// held a node back, the node would be drawn in the first column rather than not at all.
    /// </summary>
    internal static IReadOnlyDictionary<string, int> Depths(IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges)
    {
        var keys = nodes.Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        var known = edges.Where(edge => keys.Contains(edge.From) && keys.Contains(edge.To) && edge.From != edge.To).ToList();

        var depth = nodes.ToDictionary(node => node.Key, _ => 0, StringComparer.Ordinal);
        var waiting = nodes.ToDictionary(node => node.Key, node => known.Count(edge => edge.To == node.Key), StringComparer.Ordinal);
        var ready = new Queue<string>(nodes.Select(node => node.Key).Where(key => waiting[key] == 0));

        while (ready.TryDequeue(out var key))
        {
            foreach (var edge in known.Where(edge => edge.From == key))
            {
                depth[edge.To] = Math.Max(depth[edge.To], depth[key] + 1);

                if (--waiting[edge.To] == 0)
                    ready.Enqueue(edge.To);
            }
        }

        return depth;
    }
}
