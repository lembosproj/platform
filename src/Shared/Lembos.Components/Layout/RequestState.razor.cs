using Lembos.Components.Icons;
using Microsoft.AspNetCore.Components;

namespace Lembos.Components.Layout;

public partial class RequestState : ComponentBase
{
    /// <summary>The request is in flight. Takes precedence over every other state.</summary>
    [Parameter] public bool Busy { get; set; }

    /// <summary>Optional label beside the spinner, for a wait long enough to need explaining.</summary>
    [Parameter] public string? BusyLabel { get; set; }

    /// <summary>
    /// The outline of what is coming, drawn in place of the spinner while it loads. It is for a pane that a lone
    /// spinner would leave empty. The content then appears where its outline was.
    /// </summary>
    [Parameter] public RenderFragment? BusyContent { get; set; }

    /// <summary>The server's message. Non-empty means the request failed.</summary>
    [Parameter] public string? Error { get; set; }

    /// <summary>Re-runs the request. Omitted only where nothing could be retried.</summary>
    [Parameter] public EventCallback OnRetry { get; set; }

    /// <summary>
    /// The request succeeded and returned nothing. It is read only when <see cref="Busy"/> and <see cref="Error"/> are
    /// both clear, so "empty" is never shown in place of "failed".
    /// </summary>
    [Parameter] public bool IsEmpty { get; set; }

    [Parameter] public string EmptyTitle { get; set; } = "Nothing here yet";

    /// <summary>Why it is empty and what would fill it.</summary>
    [Parameter] public string? EmptyDescription { get; set; }

    [Parameter] public string EmptyIcon { get; set; } = LembosIcons.Ui.Inbox;

    /// <summary>
    /// The colour of the empty state's tile. Unset, it is the colour the frame around it passes down (a module's list
    /// passes its kind's, so an empty list shows the tile its kind has in the rail), and otherwise neutral.
    /// </summary>
    [Parameter] public MudBlazor.Color? EmptyIconColor { get; set; }

    [CascadingParameter(Name = EmptyIconColorName)] private MudBlazor.Color? FrameIconColor { get; set; }

    /// <summary>The name a frame passes its colour down under, for <see cref="EmptyIconColor"/>.</summary>
    public const string EmptyIconColorName = "EmptyIconColor";

    private MudBlazor.Color IconColor => EmptyIconColor ?? FrameIconColor ?? MudBlazor.Color.Default;

    /// <summary>An action offered from the empty state, such as creating the first one.</summary>
    [Parameter] public RenderFragment? EmptyActions { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }
}
