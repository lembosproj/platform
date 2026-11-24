using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class FilterPopover : ComponentBase
{
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    /// <summary>The value that is set, in words, or null when nothing is set.</summary>
    [Parameter] public string? ValueText { get; set; }

    [Parameter] public string AnyText { get; set; } = "Any";

    /// <summary>The field that sets it.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>Unsets the facet. The popover's Clear is offered only when there is something to clear.</summary>
    [Parameter] public EventCallback OnClear { get; set; }

    /// <summary>Set inside the filters' sheet, where the field is drawn in place (see <see cref="FilterForm"/>).</summary>
    [CascadingParameter] private FilterForm? Form { get; set; }

    private MudMenu? _menu;

    private bool Active => !string.IsNullOrWhiteSpace(ValueText);

    private string Shown => Active ? ValueText! : AnyText;

    private Task CloseAsync() => _menu?.CloseMenuAsync() ?? Task.CompletedTask;

    private async Task ClearAsync()
    {
        await OnClear.InvokeAsync();
        await CloseAsync();
    }

    /// <summary>
    /// Whether the pill's menu is open, for <c>aria-expanded</c>, so that the pill is announced as the control that
    /// opens the menu.
    /// </summary>
    private bool _open;
}
