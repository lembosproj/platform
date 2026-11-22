using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class RelatedLink : ComponentBase
{
    /// <summary>What the other entity is to this one, such as "Owner" or "Part of".</summary>
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    /// <summary>What sort of thing it is, which gives the tile its glyph, its colour and its route.</summary>
    [Parameter, EditorRequired] public EntityType Type { get; set; } = null!;

    /// <summary>Null when there is none, or the reader may not see it.</summary>
    [Parameter] public Guid? Id { get; set; }

    [Parameter] public string? Name { get; set; }

    /// <summary>A qualifier under the name, such as a blueprint's tool or a domain's type.</summary>
    [Parameter] public string? Detail { get; set; }

    /// <summary>
    /// Where the tile links to, when that is not the kind's detail page. For example, a slot on its environment's page.
    /// </summary>
    [Parameter] public string? Href { get; set; }

    /// <summary>
    /// What the tile shows when there is nothing to link to. The caller writes it, because "none" and "not shown" are
    /// different cases.
    /// </summary>
    [Parameter] public string EmptyText { get; set; } = "None";

    private string? Target =>
        Href ?? (Id is { } id && Name is not null && Type.Built ? Type.HrefFor(id) : null);

    private string ToneStyle => $"--tone: var(--mud-palette-{Type.ColorToken})";
}
