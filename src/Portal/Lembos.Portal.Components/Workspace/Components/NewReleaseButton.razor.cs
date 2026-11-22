using Lembos.Core.Authorization;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Workspace.Components;

public partial class NewReleaseButton : LembosComponentBase
{
    [Parameter, EditorRequired] public Guid ComponentId { get; set; }

    [Parameter] public string? ComponentName { get; set; }

    /// <summary>
    /// Raised with the release that was made. The page opens it, and that navigation takes the drawer's key out of
    /// the URL.
    /// </summary>
    [Parameter] public EventCallback<Guid> OnCreated { get; set; }

    private const string NewReleaseDialog = "new-release";

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
        {
            [NewReleaseDialog] = new(PermissionNames.DeliveryReleasesWrite, ShowAsync)
        };

    protected override Task OnParametersSetAsync() => OpenDialogFromUrlAsync();

    /// <summary>Set while the drawer is open. To the route, completing it is what closing the drawer means.</summary>
    private TaskCompletionSource? _open;

    private bool IsOpen => _open is not null;

    private async Task ShowAsync()
    {
        _open = new TaskCompletionSource();
        StateHasChanged();

        await _open.Task;

        _open = null;
        StateHasChanged();
    }

    private void Close() => _open?.TrySetResult();

    private void OnOpenChanged(bool open)
    {
        if (!open)
            Close();
    }

    /// <summary>
    /// The page opens the release, and that navigation also takes the drawer's key out of the URL (see
    /// EndDialogByOutcome).
    /// </summary>
    private async Task CreatedAsync(Guid id)
    {
        EndDialogByOutcome();
        Close();
        await OnCreated.InvokeAsync(id);
    }
}
