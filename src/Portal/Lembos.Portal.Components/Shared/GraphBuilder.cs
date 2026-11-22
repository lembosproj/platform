namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Assembles a relations map from what a detail page already has in hand.
/// </summary>
/// <remarks>
/// Two kinds of relation, drawn two different ways.
/// <para>
/// <b>Containment is a box.</b> A component is in a system, which is in a domain, and the picture shows this by putting
/// the boxes inside each other. A container holds its contents in rows, one kind per row. A component or a resource
/// holds what is part of it: the blueprint that designs it and the APIs it provides. Drawn as lines, containment would
/// look the same as every other line on the page.
/// </para>
/// <para>
/// <b>Everything else is a labelled line, and every line points right.</b> What depends on the page's own entity is on
/// its left. What it depends on or consumes is on its right. So each line reads from the one that depends to the one it
/// depends on. Mixed directions are the most common way that a picture like this misleads.
/// </para>
/// </remarks>
public sealed class GraphBuilder
{
    /// <summary>The row of a box that holds the blueprint designing it.</summary>
    public const string BuiltFromBand = "Built from";

    /// <summary>The row of a box that holds the APIs it provides.</summary>
    public const string ProvidesBand = "Provides";

    private readonly List<RelationNode> _nodes = [];
    private readonly List<RelationEdge> _edges = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    private readonly string _focusId;

    /// <summary>The outermost box so far, which the next <see cref="Within"/> wraps.</summary>
    private string _outermost;

    private GraphBuilder(string focusId)
    {
        _focusId = focusId;
        _outermost = focusId;
    }

    /// <summary>Starts a map around one entity: the page's own.</summary>
    public static GraphBuilder Around(Guid id, string label, EntityType kind)
    {
        var builder = new GraphBuilder(id.ToString());

        builder._nodes.Add(new RelationNode(
            builder._focusId, label, kind.Slug, kind.SolidIcon, kind.ColorToken,
            // No link: the page's own is the page you are already on, and a control that goes nowhere new looks broken
            // the first time somebody tries it.
            Href: null, IsFocus: true));

        builder._seen.Add(builder._focusId);
        return builder;
    }

    /// <summary>
    /// Wraps everything so far in a box: the system this entity sits in, then the domain that the system sits in. For
    /// an API, the box is the component that provides it.
    /// </summary>
    /// <remarks>
    /// Calls chain outward: call it again and the new box encloses the last one. The call does nothing when the id or
    /// label is missing, because a detail page reads these from optional fields, and a container that is only half
    /// known is worse than none.
    /// </remarks>
    public GraphBuilder Within(Guid? id, string? label, EntityType kind)
    {
        if (id is not { } value || string.IsNullOrWhiteSpace(label))
            return this;

        var nodeId = value.ToString();
        if (!_seen.Add(nodeId))
            return this;

        _nodes.Add(new RelationNode(nodeId, label, kind.Slug, kind.SolidIcon, kind.ColorToken, Href: kind.HrefFor(value)));

        Reparent(_outermost, nodeId);
        _outermost = nodeId;

        return this;
    }

    /// <summary>
    /// What the entity contains, in a row of its own for the kind, such as a system's components or a domain's systems.
    /// </summary>
    public GraphBuilder HoldingAll<T>(IEnumerable<T>? items, EntityType kind, Func<T, Guid> id, Func<T, string> label)
    {
        foreach (var item in items ?? [])
            Add(id(item), label(item), kind, side: 0, parent: _focusId, band: kind.Label);

        return this;
    }

    /// <summary>
    /// The blueprint that designs the entity, drawn inside its box, because it is part of what the entity is and not
    /// something it calls.
    /// </summary>
    public GraphBuilder BuiltFrom(Guid? id, string? label, EntityType kind)
    {
        Add(id, label, kind, side: 0, parent: _focusId, band: BuiltFromBand);
        return this;
    }

    /// <summary>
    /// A dependency the entity declares. An API it provides is part of it and is drawn inside its box. Anything it
    /// consumes or depends on is drawn on its right, joined by a line that says which relation it is.
    /// </summary>
    /// <param name="targetName">
    /// The target's qualified name, resolved by the schema. Null when the reader may not read that kind, because each
    /// <c>target*</c> field carries its own permission. The node then shows its kind and part of its id. That is weaker
    /// than a name, and much better than leaving the node out. "There is a resource here that you cannot see" is worth
    /// knowing, and leaving it out would draw a smaller map than the real one.
    /// </param>
    public GraphBuilder DependsOn(Guid targetId, string targetType, string relation, string? targetName)
    {
        var kind = TypeForTargetType(targetType);
        var label = targetName is { Length: > 0 } ? targetName : Unnamed(kind, targetId);

        if (relation == "Provides")
        {
            Add(targetId, label, kind, side: 0, parent: _focusId, band: ProvidesBand);
            return this;
        }

        if (Add(targetId, label, kind, side: 1, parent: null, band: null) is { } nodeId)
            _edges.Add(new RelationEdge(_focusId, nodeId, Words(relation)));

        return this;
    }

    /// <summary>
    /// Something that declares a dependency on the entity. It is drawn on the entity's left, with its line going into
    /// the entity, because a line starts from the one that depends.
    /// </summary>
    public GraphBuilder DependedOnBy(Guid sourceId, string sourceType, string relation, string? sourceName)
    {
        var kind = TypeForTargetType(sourceType);
        var label = sourceName is { Length: > 0 } ? sourceName : Unnamed(kind, sourceId);

        if (Add(sourceId, label, kind, side: -1, parent: null, band: null) is { } nodeId)
            _edges.Add(new RelationEdge(nodeId, _focusId, Words(relation)));

        return this;
    }

    public RelationsGraphData Build() => new(_nodes, _edges);

    /// <summary>A relation as a line says it: <c>DependsOn</c> as "depends on".</summary>
    public static string Words(string relation) => relation switch
    {
        "DependsOn" => "depends on",
        "Provides" => "provides",
        "Consumes" => "consumes",
        _ => relation.ToLowerInvariant()
    };

    private static string Unnamed(EntityType kind, Guid id) => $"{kind.Singular} {EntityRef.ShortId(id)}…";

    private string? Add(Guid? id, string? label, EntityType kind, int side, string? parent, string? band)
    {
        if (id is not { } value || string.IsNullOrWhiteSpace(label))
            return null;

        var nodeId = value.ToString();

        // A component that belongs to a system and also depends on something in it can name the same entity twice. Two
        // nodes with one id draw one thing twice; one node with two lines is the truth.
        if (!_seen.Add(nodeId))
            return nodeId;

        _nodes.Add(new RelationNode(
            nodeId, label, kind.Slug, kind.SolidIcon, kind.ColorToken, side, parent, kind.HrefFor(value), Band: band));
        return nodeId;
    }

    /// <summary>Moves a node into a box. Records are immutable, so the entry is replaced.</summary>
    private void Reparent(string nodeId, string parentId)
    {
        var index = _nodes.FindIndex(node => node.Id == nodeId);

        if (index >= 0)
            _nodes[index] = _nodes[index] with { Parent = parentId };
    }

    /// <summary>
    /// Maps the schema's kebab-case entity type onto a kind, falling back to Resources.
    /// </summary>
    /// <remarks>
    /// Today a resource may only depend on another resource, so the fallback is the answer nearly every time. A link
    /// that guesses wrong still lands on a detail page, and that page says clearly when the id names nothing.
    /// </remarks>
    private static EntityType TypeForTargetType(string targetType) =>
        EntityTypes.All.FirstOrDefault(kind =>
            string.Equals(kind.Slug.TrimEnd('s'), targetType, StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind.Singular.Replace(" ", "-"), targetType, StringComparison.OrdinalIgnoreCase))
        ?? EntityTypes.Resources;
}
