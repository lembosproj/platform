using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Search;

public partial class PortalSearchButton : ComponentBase
{
    [Inject] private IDialogService Dialogs { get; set; } = null!;

    /// <summary>
    /// At the top, not in a sheet at the edge as other dialogs are: a search is where the eye already is, and the
    /// results need the width.
    /// </summary>
    private static readonly DialogOptions Options = new()
    {
        Position = DialogPosition.TopCenter,
        MaxWidth = MaxWidth.Medium,
        FullWidth = true,
        NoHeader = true,
        CloseOnEscapeKey = true,

        // The field, so typing goes straight into it: the dialog's own box takes the focus otherwise.
        DefaultFocus = DefaultFocus.FirstChild
    };

    private Task OpenAsync() => OpenAsync(Dialogs);

    /// <summary>
    /// Opens the search, over everything the person may read, or narrowed to one entity's documentation, as its Docs
    /// tab opens it. Returns once it is closed.
    /// </summary>
    public static async Task OpenAsync(IDialogService dialogs, SearchScope? scope = null)
    {
        var dialog = await dialogs.ShowAsync<PortalSearchDialog>(
            "Search", new DialogParameters<PortalSearchDialog> { { search => search.Scope, scope } }, Options);

        await dialog.Result;
    }
}
