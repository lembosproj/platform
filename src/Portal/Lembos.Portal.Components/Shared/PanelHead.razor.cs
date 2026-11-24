using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class PanelHead : ComponentBase
{
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;

    /// <summary>What the list belongs inside, shown before its title. For example, the groups that contain a group.</summary>
    [Parameter] public string? Within { get; set; }

    /// <summary>How many rows there are, beside the title. Null while that is not known.</summary>
    [Parameter] public int? Count { get; set; }

    /// <summary>
    /// What the tab's chip counts when this head's title is the tab's, if not <see cref="Count"/>: a list narrowed by a
    /// filter still counts all of its rows on its tab.
    /// </summary>
    [Parameter] public int? TabCount { get; set; }

    /// <summary>An explanation the title cannot give, such as a <c>CardNote</c>. Shown at the start of the line.</summary>
    [Parameter] public RenderFragment? Note { get; set; }

    /// <summary>The list's filters, drawn as form fields in a <see cref="FilterSheet"/>.</summary>
    [Parameter] public RenderFragment? Filters { get; set; }

    [Parameter] public int ActiveFilterCount { get; set; }

    [Parameter] public EventCallback OnClearFilters { get; set; }

    /// <summary>The permission the list is read with, which its filter sheet opens under. Required with filters.</summary>
    [Parameter] public string? FilterPermission { get; set; }

    /// <summary>The filter sheet's key in the address, where one page has several lists that filter.</summary>
    [Parameter] public string FilterKey { get; set; } = "filters";

    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>What the list is searched for. The search is drawn only where its change is handled.</summary>
    [Parameter] public string? Search { get; set; }

    [Parameter] public EventCallback<string?> SearchChanged { get; set; }

    /// <summary>
    /// True where the list has no rows with nothing set to narrow it. The search and the funnel are then drawn
    /// disabled: offered, they promised rows that are not there.
    /// </summary>
    [Parameter] public bool NothingToNarrow { get; set; }

    private string SearchLabel => $"Search {Title.ToLowerInvariant()}";

    /// <summary>The tabs the list is drawn in, if any.</summary>
    [CascadingParameter] private MudTabs? Tabs { get; set; }

    /// <summary>A detail page's tabs, whose chip carries the count of a list titled as its tab is.</summary>
    [CascadingParameter] private DetailTabs? DetailTabs { get; set; }

    private bool RepeatsItsTab => TabTitles.Repeats(Tabs?.ActivePanel?.Text, Title);

    /// <summary>
    /// The count the head draws, if any. Not under a tab titled as the list, whose chip already says it, and not at none,
    /// as a module's is not: the empty list says so itself.
    /// </summary>
    private int? ShownCount => Count is > 0 && !RepeatsItsTab && !(HasSearch && TabCounts) ? Count : null;

    private bool HasSearch => SearchChanged.HasDelegate;

    /// <summary>The open tab shows a count of its own in its chip.</summary>
    private bool TabCounts => DetailTabs?.Counts(Tabs?.ActivePanel) == true;

    /// <summary>
    /// False while the list is narrowed and knows only how many rows match: the tab's chip counts the whole list, and a
    /// search must not shrink it. The chip keeps the last whole count.
    /// </summary>
    [Parameter] public bool CountsItsTab { get; set; } = true;

    protected override void OnParametersSet()
    {
        if (CountsItsTab && RepeatsItsTab && (TabCount ?? Count) is { } count)
            DetailTabs?.CountFor(Tabs?.ActivePanel, count);
    }
}
