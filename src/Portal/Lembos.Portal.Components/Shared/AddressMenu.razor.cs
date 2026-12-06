using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class AddressMenu : ComponentBase
{
    [Inject] private PortalInterop Interop { get; set; } = null!;

    [Inject] private ISnackbar Snackbar { get; set; } = null!;

    /// <summary>The address: an absolute http or https URL.</summary>
    [Parameter, EditorRequired] public string Url { get; set; } = null!;

    /// <summary>What it is shown by: the output that published it, such as <c>url</c>.</summary>
    [Parameter, EditorRequired] public string Name { get; set; } = null!;

    /// <summary>
    /// The address without its scheme, as a person reads it: "order-api-default.sandbox.northwind.dev.localhost:4480",
    /// with its path where it has one, and the output's name before it where that is not url.
    /// </summary>
    private string Shown
    {
        get
        {
            var where = Uri.TryCreate(Url, UriKind.Absolute, out var address)
                ? address.Authority + (address.PathAndQuery == "/" ? string.Empty : address.PathAndQuery)
                : Url;

            return Name == "url" ? where : $"{Name} · {where}";
        }
    }

    // Says what the browser did: the clipboard refuses outside a secure context.
    private async Task CopyAsync()
    {
        bool copied;

        try
        {
            copied = await Interop.CopyTextAsync(Url);
        }
        catch (JSException)
        {
            copied = false;
        }

        if (copied)
            Snackbar.Add($"Copied {Url}", Severity.Success);
        else
            Snackbar.Add("The browser would not allow copying. Hover the name and copy the address shown.", Severity.Warning);
    }
}
