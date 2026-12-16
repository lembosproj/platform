using Lembos.Components.Icons;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Lembos.Portal.Components.Shared;

public partial class ListHeadButton : ComponentBase
{
    /// <summary>What the act does, such as "New component": the tooltip and the button's accessible name.</summary>
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    /// <summary>
    /// The words beside the icon on a wide screen: the verb alone ("New", "Add"), since the list it heads already says
    /// what it adds to. Set it where the first word of <see cref="Label"/> is not enough ("Mark all read").
    /// </summary>
    [Parameter] public string? Text { get; set; }

    [Parameter] public string Icon { get; set; } = LembosIcons.Ui.Add;

    [Parameter] public EventCallback<MouseEventArgs> OnClick { get; set; }

    /// <summary>
    /// Drawn in a menu's activator, inside <c>MenuTrigger</c>: the menu's own element is then the control, so this one
    /// is drawn as a span and carries no name of its own.
    /// </summary>
    [Parameter] public bool InMenu { get; set; }

    [Parameter] public bool Disabled { get; set; }

    /// <summary>Why the act is not offered, shown in place of the label while it is disabled.</summary>
    [Parameter] public string? DisabledReason { get; set; }

    /// <summary>The permission the act's contract declares. A reader without it is not offered the act.</summary>
    [Parameter] public string? Permission { get; set; }

    private string Shown => Text ?? Label.Split(' ', 2)[0];
}
