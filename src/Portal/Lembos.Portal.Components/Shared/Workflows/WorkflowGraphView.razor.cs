using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Graphs;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>The groups an environment holds, folded into one card, and what they add up to together.</summary>
/// <param name="Key">The card's key in the graph, which the lines to and from the folded groups meet.</param>
public sealed record FoldedGroups(string Key, string BoxKey, IReadOnlyList<GraphNode> Nodes);

/// <summary>
/// An environment's way in and way out. On its left is its entry gate, or a small circle where it has none. On its
/// right is a small circle where an environment comes after it. The lines between environments meet these.
/// </summary>
/// <param name="Entry">Its entry gate's key, where it has one.</param>
/// <param name="Exit">Its exit gate's key, where it has one. No line goes to it from the work in its box.</param>
/// <param name="In">The circle on its left, where it has no entry gate.</param>
/// <param name="Out">
/// The circle on its right, where something comes after it. This is its exit gate's own key where it has one, so the
/// lines to the environments after it start at the exit gate.
/// </param>
/// <param name="Members">What is drawn in the box, by the keys its lines use.</param>
public sealed record BoxPorts(string? Entry, string? Exit, string? In, string? Out, IReadOnlySet<string> Members);

public partial class WorkflowGraphView : ComponentBase
{
    /// <summary>A workflow's graph, as the server lays it out.</summary>
    [Parameter] public IWorkflowGraphFields? Graph { get; set; }

    /// <summary>
    /// A graph worked out here instead, such as a version's path. It is drawn as a workflow's graph is, so the path an
    /// author designs reads as the release that walks it. Nothing in it has run, so no status is shown.
    /// </summary>
    [Parameter] public GraphShape? Shape { get; set; }

    /// <summary>What each group did in the attempt shown, and what kind of work it is, by its key.</summary>
    [Parameter, EditorRequired]
    public IReadOnlyDictionary<string, GroupWork> Work { get; set; } =
        new Dictionary<string, GroupWork>();

    /// <summary>The group open beside the graph.</summary>
    [Parameter] public string? Selected { get; set; }

    /// <summary>
    /// The address a node opens. That is a group's steps, or what a slot reads for a path not yet walked. A node it
    /// gives no address for opens nothing, and so does every node when it is not set.
    /// </summary>
    [Parameter] public Func<string, string?>? HrefFor { get; set; }

    /// <summary>
    /// What an environment's box offers in its head, by the box's key. For example, a draft's stage is edited from
    /// there.
    /// </summary>
    [Parameter] public RenderFragment<string>? BoxActions { get; set; }

    /// <summary>
    /// A mark at the end of a card, by its group's key. It shows what the card opens, where that is not its group's
    /// steps. The card stays the link, and the mark only says where it goes.
    /// </summary>
    [Parameter] public RenderFragment<string>? CardMark { get; set; }

    [Parameter] public string Label { get; set; } = "Workflow";

    /// <summary>
    /// How many groups of work an environment shows before they fold into one card. With more than this, a release over
    /// many slots would push the steps far down the page.
    /// </summary>
    internal const int FoldAbove = 6;

    private IReadOnlyList<GraphColumn> _columns = [];
    private IReadOnlyList<GraphEdge> _edges = [];
    private Dictionary<string, GraphNode> _nodes = new(StringComparer.Ordinal);

    /// <summary>The environments a reader unfolded, by their box's key.</summary>
    private readonly HashSet<string> _unfolded = new(StringComparer.Ordinal);

    /// <summary>
    /// The environments folded now, by their box's key, and which card each folded group is drawn as.
    /// </summary>
    private Dictionary<string, FoldedGroups> _folds = new(StringComparer.Ordinal);
    private Dictionary<string, string> _foldedInto = new(StringComparer.Ordinal);

    /// <summary>Each environment's circles, by its box's key, and the box each drawn key is in.</summary>
    private Dictionary<string, BoxPorts> _ports = new(StringComparer.Ordinal);
    private Dictionary<string, BoxPorts> _portsOf = new(StringComparer.Ordinal);

    /// <remarks>
    /// The start node is left out. The details' head already shows who started the work, and a node for it would take a
    /// column of its own for nothing a reader acts on.
    /// </remarks>
    protected override void OnParametersSet()
    {
        var shape = Shape ?? ShapeOf(Graph ?? throw new InvalidOperationException("A graph needs a workflow's graph or a shape."));

        _nodes = shape.Nodes
            .Where(node => node.GroupKey is not null)
            .ToDictionary(node => node.Key, StringComparer.Ordinal);

        _edges = WorkflowGraphLayout.Direct(
            [.. shape.Edges.Where(edge => _nodes.ContainsKey(edge.From) && _nodes.ContainsKey(edge.To))]);

        _columns = Merged(WorkflowGraphLayout.Of([.. _nodes.Values], _edges, shape.Boxes));

        PlanFolds();
    }

    /// <summary>
    /// The columns as they are drawn. A stage's box is titled by its stage ("Production"). A stage that holds one
    /// environment is drawn as that environment's box, titled by both ("Production · northwind/prod"). So a release
    /// into one place is one box rather than a box around a box.
    /// </summary>
    private static IReadOnlyList<GraphColumn> Merged(IReadOnlyList<GraphColumn> columns) =>
    [
        .. columns.Select(column => new GraphColumn(
        [
            .. column.Items.Select(item => item switch
            {
                GraphBoxItem { Columns: [{ Items: [GraphBoxItem only] }] } outer =>
                    only with
                    {
                        Box = only.Box with
                        {
                            Title = $"{EnvironmentStages.Label(outer.Box.Title)} · {only.Box.Title}",
                            ParentKey = outer.Box.ParentKey
                        }
                    },
                GraphBoxItem outer => outer with { Box = outer.Box with { Title = EnvironmentStages.Label(outer.Box.Title) } },
                _ => item
            })
        ]))
    ];

    private static GraphShape ShapeOf(IWorkflowGraphFields graph) =>
        new(
            [.. graph.Nodes.Select(node => new GraphNode(node.Key, node.Label, node.GroupKey, node.BoxKey))],
            [.. graph.Edges.Select(edge => new GraphEdge(edge.From, edge.To))],
            [.. graph.Boxes.Select(box => new GraphBox(box.Key, box.Title, box.Caption, box.ParentKey))]);

    /// <summary>Whether what is drawn has run. A version's path has not run, so its nodes show no status.</summary>
    private bool Walked => Shape is null;

    private string? HrefOf(GraphNode node) => HrefFor is { } href && node.GroupKey is { } group ? href(group) : null;

    /// <summary>
    /// The lines between what is drawn. A line to or from a folded group meets its environment's card instead, once.
    /// Inside an environment, its gates draw no lines to its work. The gates sit on the box's edges, so they already
    /// say that what is inside comes after the way in and before the way out. A line between environments leaves by the
    /// way out and enters by the way in. Each way is a gate, or the circle where there is no gate.
    /// </summary>
    private IReadOnlyList<FlowEdge> Edges
    {
        get
        {
            var lines = new List<(string From, string To, string? Tone)>();

            foreach (var edge in _edges)
            {
                var (from, to, tone) = (Drawn(edge.From), Drawn(edge.To), ToneOf(edge));
                var (fromBox, toBox) = (_portsOf.GetValueOrDefault(from), _portsOf.GetValueOrDefault(to));

                if (from == to || fromBox is not null && fromBox == toBox && (from == fromBox.Entry || to == fromBox.Exit))
                    continue;

                if (fromBox != toBox)
                {
                    if (fromBox?.Out is { } way && from != fromBox.Exit && from != way)
                    {
                        lines.Add((from, way, tone));
                        from = way;
                    }

                    if (toBox?.In is { } door && to != toBox.Entry)
                    {
                        lines.Add((door, to, tone));
                        to = door;
                    }
                }

                lines.Add((from, to, tone));
            }

            return [.. lines.DistinctBy(line => (line.From, line.To)).Select(line => new FlowEdge(line.From, line.To, line.Tone))];
        }
    }

    /// <summary>The key a node is drawn under: its own, or its folded environment's card.</summary>
    private string Drawn(string nodeKey) => _foldedInto.GetValueOrDefault(nodeKey, nodeKey);

    /// <summary>
    /// How a line between two groups is drawn: by how far the work got, or plain where either is folded.
    /// </summary>
    private string? ToneOf(GraphEdge edge) =>
        _foldedInto.ContainsKey(edge.From) || _foldedInto.ContainsKey(edge.To)
            ? null
            : WorkflowPresentation.EdgeTone(StatusOf(edge.From), StatusOf(edge.To), fromStart: false);

    private GroupWork? WorkOf(GraphNode node) =>
        node.GroupKey is { } group && Work.TryGetValue(group, out var work) ? work : null;

    private StepStatus? StatusOf(string nodeKey) =>
        _nodes.TryGetValue(nodeKey, out var node) ? WorkOf(node)?.Status : null;

    private bool IsGate(GraphNode node) => WorkOf(node)?.IsGate ?? false;

    /// <summary>
    /// A box's gates and what lies between them: its entry gate in its first column and its exit gate in its last,
    /// drawn as pills on its edges, and the work between them drawn inside.
    /// </summary>
    private (GraphNode? Entry, GraphNode? Exit, IReadOnlyList<GraphColumn> Between) Split(IReadOnlyList<GraphColumn> columns)
    {
        var entry = columns is [{ Items: [GraphNodeItem first] }, ..] && IsGate(first.Node) ? first.Node : null;
        var exit = columns is [_, .., { Items: [GraphNodeItem last] }] && IsGate(last.Node) ? last.Node : null;

        IReadOnlyList<GraphColumn> between =
        [
            .. columns
                .Select(column => new GraphColumn([.. column.Items.Where(item => item is not GraphNodeItem gate || (gate.Node != entry && gate.Node != exit))]))
                .Where(column => column.Items.Count > 0)
        ];

        return (entry, exit, between);
    }

    /// <summary>
    /// Folds each environment holding more groups of work than <see cref="FoldAbove"/>, unless the reader unfolded it
    /// or the group open is in it.
    /// </summary>
    private void PlanFolds()
    {
        _folds = new Dictionary<string, FoldedGroups>(StringComparer.Ordinal);
        _foldedInto = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (boxKey, columns) in LeafBoxes(_columns))
        {
            var work = Split(columns).Between.SelectMany(NodesIn).ToList();

            if (work.Count <= FoldAbove || _unfolded.Contains(boxKey) || work.Any(node => node.GroupKey == Selected))
                continue;

            var fold = new FoldedGroups($"fold-{boxKey}", boxKey, work);
            _folds[boxKey] = fold;

            foreach (var node in work)
                _foldedInto[node.Key] = fold.Key;
        }

        PlanPorts();
    }

    /// <summary>Finds each environment's gates, and gives it a circle on each side it has no gate on.</summary>
    private void PlanPorts()
    {
        _ports = new Dictionary<string, BoxPorts>(StringComparer.Ordinal);
        _portsOf = new Dictionary<string, BoxPorts>(StringComparer.Ordinal);

        foreach (var (boxKey, columns) in LeafBoxes(_columns))
        {
            var (entry, exit, _) = Split(columns);
            var members = columns.SelectMany(NodesIn).Select(node => Drawn(node.Key)).ToHashSet(StringComparer.Ordinal);
            // The exit gate is drawn as the circle, under its own key: like the entry gate on the other edge, it draws no
            // line to the work in its box, only to the environments after it. Where none comes after, the circle led
            // nowhere, so there is none.
            var leads = _edges.Any(edge => members.Contains(Drawn(edge.From)) && !members.Contains(Drawn(edge.To)));
            var ports = new BoxPorts(
                entry?.Key,
                exit?.Key,
                entry is null ? $"in-{boxKey}" : null,
                exit is null ? $"out-{boxKey}" : leads ? exit.Key : null,
                members);

            _ports[boxKey] = ports;

            foreach (var member in members)
                _portsOf[member] = ports;
        }
    }

    /// <summary>
    /// The boxes that hold groups rather than other boxes. These are environments' boxes, with the columns inside them.
    /// </summary>
    private static IEnumerable<(string Key, IReadOnlyList<GraphColumn> Columns)> LeafBoxes(IReadOnlyList<GraphColumn> columns)
    {
        foreach (var box in columns.SelectMany(column => column.Items).OfType<GraphBoxItem>())
        {
            var inner = box.Columns.SelectMany(column => column.Items).OfType<GraphBoxItem>().ToList();

            if (inner.Count == 0)
            {
                yield return (box.Box.Key, box.Columns);
                continue;
            }

            foreach (var leaf in LeafBoxes(box.Columns))
                yield return leaf;
        }
    }

    private static IEnumerable<GraphNode> NodesIn(GraphColumn column) =>
        column.Items.SelectMany(item => item switch
        {
            GraphNodeItem node => [node.Node],
            GraphBoxItem box => box.Columns.SelectMany(NodesIn),
            _ => []
        });

    private void Unfold(string boxKey)
    {
        _unfolded.Add(boxKey);
        PlanFolds();
    }

    private void Fold(string boxKey)
    {
        _unfolded.Remove(boxKey);
        PlanFolds();
    }

    /// <summary>
    /// What a folded environment's groups add up to: how many passed, wait, failed, and have yet to run.
    /// </summary>
    private string FoldedSummary(FoldedGroups fold)
    {
        var statuses = fold.Nodes.Select(node => WorkOf(node)?.Status).ToList();
        var parts = new[]
        {
            (statuses.Count(WorkflowPresentation.HasPassed), "done"),
            (statuses.Count(status => status is StepStatus.Running or StepStatus.Waiting), "under way"),
            (statuses.Count(status => status is StepStatus.Failed or StepStatus.Rejected), "failed"),
            (statuses.Count(status => status is StepStatus.Cancelled or StepStatus.Superseded), "stopped"),
            (statuses.Count(status => status is null or StepStatus.Pending), "to go")
        };

        return string.Join(" · ", parts.Where(part => part.Item1 > 0).Select(part => $"{part.Item1} {part.Item2}"));
    }

    /// <summary>What a folded environment's groups change together.</summary>
    private (int Add, int Change, int Destroy) FoldedChanges(FoldedGroups fold)
    {
        var changes = fold.Nodes.Select(node => WorkOf(node)?.Changes).OfType<IChangeCountsFields>().ToList();

        return (changes.Sum(each => each.Add), changes.Sum(each => each.Change), changes.Sum(each => each.Destroy));
    }

    /// <summary>The tone a gate is drawn in, from its status.</summary>
    private static string ToneOf(StepStatus? status) => status switch
    {
        StepStatus.Succeeded => "done",
        StepStatus.Running => "run",
        StepStatus.Waiting => "wait",
        StepStatus.Failed or StepStatus.Rejected => "fail",
        StepStatus.Cancelled or StepStatus.Superseded => "stop",
        StepStatus.Inactive or StepStatus.Skipped => "quiet",
        _ => "idle"
    };

    private string TitleOf(GraphNode node, StepStatus? status, string? note = null) =>
        Walked
            ? $"{node.Label}: {(status is { } known ? StatusPresentation.Label(known) : "not reached")}{(note is { Length: > 0 } ? $", {note}" : null)}"
            : $"{node.Label}{(note is { Length: > 0 } ? $": {note}" : null)}";
}
