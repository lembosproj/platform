using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class EntityRef : ComponentBase
{
    [Parameter, EditorRequired] public Guid Id { get; set; }

    /// <summary>What the entity is. Null when the page does not know. The reference then renders as text.</summary>
    [Parameter] public EntityType? Type { get; set; }

    /// <summary>Its name, when the page has it. Otherwise the reference shows the short id.</summary>
    [Parameter] public string? Name { get; set; }

    /// <summary>
    /// The short form, for text that cannot hold a component, such as a page title or a table cell built as a
    /// string.
    /// </summary>
    public static string ShortId(Guid id) => id.ToString()[..8];
}
