using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class CopyableValue : ComponentBase, IDisposable
{
    [Inject] private PortalInterop Interop { get; set; } = null!;

    [Inject] private ISnackbar Snackbar { get; set; } = null!;

    /// <summary>The whole value: what is copied, and shown on hover.</summary>
    [Parameter, EditorRequired] public string Value { get; set; } = null!;

    /// <summary>
    /// What is shown in its place, such as a digest shortened in the middle. Null shows the whole value.
    /// </summary>
    [Parameter] public string? Shown { get; set; }

    /// <summary>Its own page, such as a commit's page on its source host. Null means it is not a link.</summary>
    [Parameter] public string? Href { get; set; }

    /// <summary>What the copy button copies, for a screen reader, such as "the digest".</summary>
    [Parameter] public string Label { get; set; } = "the value";

    private bool _copied;

    private Timer? _resetCopied;

    private async Task CopyAsync()
    {
        // Reports what the browser did: the clipboard refuses outside a secure context, and a check mark shown anyway
        // would send the reader off to paste something they do not have.
        if (!await Interop.CopyTextAsync(Value))
        {
            Snackbar.Add("The browser would not allow copying. Select the text and copy it manually.", Severity.Warning);
            return;
        }

        _copied = true;

        _resetCopied?.Dispose();
        _resetCopied = new Timer(_ => InvokeAsync(() =>
        {
            _copied = false;
            StateHasChanged();
        }), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _resetCopied?.Dispose();
        GC.SuppressFinalize(this);
    }
}
