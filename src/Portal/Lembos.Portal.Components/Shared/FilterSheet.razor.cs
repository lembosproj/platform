using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class FilterSheet : LembosComponentBase
{
    /// <summary>The sheet's title, such as "Filter components".</summary>
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;

    /// <summary>The filters: <c>FilterToggle</c>, <c>FilterMenu</c> and <c>FilterPopover</c>, drawn as form fields.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>How many filters are set: the funnel's badge, and whether the sheet offers to clear them.</summary>
    [Parameter] public int ActiveCount { get; set; }

    /// <summary>True where the list has no rows and nothing narrows it, so there is nothing for a filter to narrow.</summary>
    [Parameter] public bool Disabled { get; set; }

    /// <summary>Unsets every filter. The list provides it, because its filters live in its address.</summary>
    [Parameter] public EventCallback OnClear { get; set; }

    /// <summary>The permission the list is read with: narrowing it changes nothing.</summary>
    [Parameter, EditorRequired] public string Permission { get; set; } = string.Empty;

    /// <summary>The sheet's key in the address.</summary>
    [Parameter] public string Key { get; set; } = "filters";

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
        {
            [Key] = new(Permission, ShowAsync)
        };

    /// <summary>Set while the sheet is open. To the route, completing it is what closing the sheet means.</summary>
    private TaskCompletionSource? _open;

    private bool IsOpen => _open is not null;

    private MudDialog? _sheet;

    /// <summary>
    /// Not closed by a navigation: every filter the reader changes in it is one, and the sheet stays open while they
    /// narrow. Its address key decides when it shows, as for every dialog (ADR017).
    /// </summary>
    /// <remarks>
    /// MudBlazor's provider also counts the first navigation after a page load as leaving the page, so a sheet opened
    /// from a link closed at the first filter changed in it.
    /// </remarks>
    private static readonly DialogOptions SheetOptions = new() { CloseOnNavigation = false };

    private async Task ShowAsync()
    {
        _open = new TaskCompletionSource();
        StateHasChanged();

        await _open.Task;

        _open = null;
        StateHasChanged();
    }

    private void Close() => _open?.TrySetResult();

    private void OnVisibleChanged(bool visible)
    {
        if (!visible)
            Close();
    }

    /// <summary>Leaving the page closes the sheet, which no navigation closes any more.</summary>
    protected override void OnDisposing()
    {
        _open?.TrySetResult();
        _ = _sheet?.CloseAsync();
    }
}
