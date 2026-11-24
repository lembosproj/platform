using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class ListPanel : ComponentBase
{
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;


    /// <summary>
    /// What the list belongs inside, shown before its title. For example, the groups that contain a group.
    /// </summary>
    [Parameter] public string? Within { get; set; }

    /// <summary>How many rows there are in all, beside the title. Null while that is not known.</summary>
    [Parameter] public int? Count { get; set; }

    /// <summary>
    /// An explanation that the title cannot give, such as a <c>CardNote</c>. It is shown before the actions.
    /// </summary>
    [Parameter] public RenderFragment? Note { get; set; }

    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>What sits on a line of its own under the head and is not a filter, such as what a list reaches through.</summary>
    [Parameter] public RenderFragment? Toolbar { get; set; }

    /// <summary>The list's filters, behind the head's funnel (see <see cref="PanelHead.Filters"/>).</summary>
    [Parameter] public RenderFragment? Filters { get; set; }

    [Parameter] public int ActiveFilterCount { get; set; }

    [Parameter] public EventCallback OnClearFilters { get; set; }

    /// <summary>The permission the list is read with. Required with <see cref="Filters"/>.</summary>
    [Parameter] public string? FilterPermission { get; set; }

    /// <summary>The filter sheet's key in the address, where one page has several lists that filter.</summary>
    [Parameter] public string FilterKey { get; set; } = "filters";

    /// <summary>What the rows are searched for. The head draws a search only where its change is handled.</summary>
    [Parameter] public string? Search { get; set; }

    [Parameter] public EventCallback<string?> SearchChanged { get; set; }

    /// <inheritdoc cref="PanelHead.NothingToNarrow"/>
    [Parameter] public bool NothingToNarrow { get; set; }

    /// <inheritdoc cref="PanelHead.CountsItsTab"/>
    [Parameter] public bool CountsItsTab { get; set; } = true;

    /// <summary>
    /// Insets the body by the head's own margin, for content that is not a table. A table carries its inset in its
    /// cells, so its rules and hover run to the edges of the box.
    /// </summary>
    [Parameter] public bool Padded { get; set; }

    /// <summary>
    /// How the list shares the tab's height with other lists in the same tab. See <see cref="ListSizings.Stacked"/>.
    /// </summary>
    [Parameter] public ListSizing Sizing { get; set; } = ListSizing.Fill;

    private string? SizingClass => Sizing switch
    {
        ListSizing.Content => " list-panel-content",
        ListSizing.Bounded => " list-panel-bounded",
        ListSizing.Rest => " list-panel-rest",
        ListSizing.Share => " list-panel-share",
        _ => null
    };

    [Parameter] public RenderFragment? ChildContent { get; set; }
}
