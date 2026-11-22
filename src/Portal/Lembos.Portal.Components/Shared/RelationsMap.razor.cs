using Lembos.Portal.Components.Shared.Graphs;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class RelationsMap : ComponentBase
{
    [Parameter, EditorRequired] public RelationsGraphData Data { get; set; } = RelationsGraphData.Empty;

    /// <summary>Shown instead of an empty map when there is nothing to draw.</summary>
    [Parameter] public string EmptyDescription { get; set; } = "Nothing is linked to this yet.";

    /// <summary>A caveat about what the picture covers, for a map built from a page of a longer list.</summary>
    [Parameter] public string? Note { get; set; }

    private RelationsGraphData? _laidOut;
    private IReadOnlyList<GraphColumn> _columns = [];
    private IReadOnlyList<FlowEdge> _edges = [];
    private Dictionary<string, RelationNode> _byId = new(StringComparer.Ordinal);

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(_laidOut, Data))
            return;

        _laidOut = Data;
        _columns = RelationsLayout.Of(Data);
        _edges = RelationsLayout.Edges(Data);
        _byId = Data.Nodes.DistinctBy(node => node.Id).ToDictionary(node => node.Id, StringComparer.Ordinal);
    }

    private RelationNode? NodeById(string id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// A qualified name that breaks after its slash rather than inside a word: "ordering/" over "orders-api".
    /// Each part stays whole where it fits a line (<c>map-name-part</c>), and breaks at hyphens only when it does not.
    /// </summary>
    private static RenderFragment NameOf(string name) => builder =>
    {
        var parts = name.Split('/');

        for (var index = 0; index < parts.Length; index++)
        {
            if (index > 0)
                builder.AddMarkupContent(0, "<wbr>");

            builder.OpenElement(1, "span");
            builder.AddAttribute(2, "class", "map-name-part");
            builder.AddContent(3, index < parts.Length - 1 ? $"{parts[index]}/" : parts[index]);
            builder.CloseElement();
        }
    };

    private static EntityType? TypeOf(RelationNode node) => EntityTypes.BySlug(node.Type);

    private static string CardClass(RelationNode node) =>
        $"map-card map-tone-{node.Colour}{(node.IsFocus ? " map-own" : null)}";

    /// <summary>A box's tone, and whether it is the page's own.</summary>
    private string? BoxClassOf(GraphBoxItem box) =>
        NodeById(box.Box.Key) is { } node ? $"map-box map-tone-{node.Colour}{(node.IsFocus ? " map-own" : null)}" : null;
}
