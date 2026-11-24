using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

/// <remarks>Parameters here rather than in the markup, so that C# that renders it compiles under dotnet format.</remarks>
public partial class ModuleBrowser : ComponentBase
{
    /// <summary>The aggregate in view. Names what the search looks through.</summary>
    [Parameter, EditorRequired] public EntityType Type { get; set; } = null!;

    /// <summary>
    /// The page's one action, a <see cref="ListHeadButton"/> behind its permission, drawn after the count.
    /// </summary>
    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>
    /// Facets. Offer only what the schema can filter on. A control that narrows nothing is worse than no control,
    /// because it makes the results look narrowed.
    /// </summary>
    [Parameter] public RenderFragment? Filters { get; set; }

    /// <summary>
    /// How many facets are set. When any is set, the filters offer Clear at the end of their row.
    /// </summary>
    [Parameter] public int ActiveFilterCount { get; set; }

    /// <summary>Unsets every facet. The page provides it, because the facets live in the page's URL.</summary>
    [Parameter] public EventCallback OnClearFilters { get; set; }

    [Parameter] public string? Search { get; set; }

    /// <summary>Omit to render no search box, for an aggregate whose query takes no search term.</summary>
    [Parameter] public EventCallback<string?> SearchChanged { get; set; }

    /// <summary>
    /// How many items there are, shown at the end of the head: a <c>ResultCount</c> and anything that qualifies it.
    /// </summary>
    [Parameter] public RenderFragment? Count { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }
}
