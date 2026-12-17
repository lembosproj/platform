using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Search;

public partial class PortalSearchShortcut : ComponentBase, IAsyncDisposable
{
    [Inject] private IDialogService Dialogs { get; set; } = null!;
    [Inject] private PortalInterop Interop { get; set; } = null!;

    private DotNetObjectReference<PortalSearchShortcut>? _self;
    private int? _shortcut;
    private bool _open;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        _self = DotNetObjectReference.Create(this);

        try
        {
            _shortcut = await Interop.WatchSearchShortcutAsync(_self);
        }
        catch (JSDisconnectedException) { }
    }

    [JSInvokable]
    public Task OpenFromShortcut() => InvokeAsync(async () =>
    {
        // Pressed again with the search open, it would stack a second one on it.
        if (_open)
            return;

        _open = true;

        try
        {
            await PortalSearchButton.OpenAsync(Dialogs);
        }
        finally
        {
            _open = false;
        }
    });

    public async ValueTask DisposeAsync()
    {
        if (_shortcut is { } id)
            await Interop.UnwatchSearchShortcutAsync(id);

        _self?.Dispose();
    }
}
