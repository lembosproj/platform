using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks.Dialogs;

public partial class WebhookSigningKey : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;

    [Inject] private PortalInterop Interop { get; set; } = null!;

    [Inject] private ISnackbar Snackbar { get; set; } = null!;

    /// <summary>
    /// The key as adding or rotating answered it. It has the Standard Webhooks form: <c>whsec_</c> and then the key in
    /// base64.
    /// </summary>
    [Parameter, EditorRequired] public IWebhookSigningKeyFields Key { get; set; } = null!;

    /// <summary>Whether this key replaced an old key. The old key goes on signing beside it for a day.</summary>
    [Parameter] public bool Rotated { get; set; }

    private bool _copied;

    private async Task CopyAsync()
    {
        // What the browser did, not what was asked: outside a secure context the clipboard refuses, and a check mark
        // shown regardless would close this on a key nobody has.
        try
        {
            _copied = await Interop.CopyTextAsync(Key.SigningKey);
        }
        catch (JSException)
        {
            _copied = false;
        }

        if (!_copied)
            Snackbar.Add("The browser would not allow copying. Select the key and copy it.", Severity.Warning);
    }
}
