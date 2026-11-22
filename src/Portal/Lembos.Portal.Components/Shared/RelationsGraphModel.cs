namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One thing in a relations map.
/// </summary>
/// <param name="Type">The aggregate's slug, such as <c>components</c> or <c>software-systems</c>.</param>
/// <param name="Colour">
/// The palette token this kind is drawn in, taken from <see cref="EntityType.ColorToken"/>. It is carried on the node
/// rather than looked up by the drawing in a table of its own. The legend and the picture have to agree, and two
/// tables kept by hand are how they stop agreeing.
/// </param>
/// <param name="Side">
/// Where a thing outside the page's own is placed. Negative is on the left: what depends on the page's own. Positive is
/// on the right: what it depends on. Zero is in the middle, with the page's own. Ignored for a thing inside a box.
/// </param>
/// <param name="Parent">
/// The thing this one sits inside, or null. Containment is drawn as containment: a component is <em>in</em> a system,
/// which is <em>in</em> a domain. A box inside a box says that in a way an arrow cannot. An arrow has to be read, and
/// its direction learnt. Beside an arrow that means "depends on", it would look like the same kind of fact.
/// </param>
/// <param name="Band">
/// The row it is drawn in inside its box. The row is named for what it holds, such as "Components", "Built from" or
/// "Provides", so a container's contents read one kind at a time. Null for the one thing that a box was drawn around.
/// </param>
public sealed record RelationNode(
    string Id,
    string Label,
    string Type,
    string Icon,
    string Colour,
    int Side = 0,
    string? Parent = null,
    string? Href = null,
    bool IsFocus = false,
    string? Band = null);

/// <summary>
/// One relation drawn as a line, for the relations that are not containment.
/// </summary>
/// <param name="Label">
/// What the relation <em>is</em>, such as "depends on" or "consumes". The words are needed: an unlabelled line between
/// a component and a resource could mean "provisions" as easily as "reads from". A reader who guesses wrong has learnt
/// something false from a picture.
/// </param>
public sealed record RelationEdge(string Source, string Target, string? Label = null);

/// <summary>A whole relations map, as the page builds it.</summary>
public sealed record RelationsGraphData(IReadOnlyList<RelationNode> Nodes, IReadOnlyList<RelationEdge> Edges)
{
    public static RelationsGraphData Empty { get; } = new([], []);

    /// <summary>
    /// Whether there is a picture worth drawing.
    /// </summary>
    /// <remarks>
    /// More than one node, rather than more than one edge. A system inside a domain has no lines at all, and it is
    /// still the shape somebody came here to see.
    /// </remarks>
    public bool IsMeaningful => Nodes.Count > 1;
}
