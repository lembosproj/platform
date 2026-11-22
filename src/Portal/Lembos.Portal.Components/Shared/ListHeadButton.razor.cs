using Lembos.Components.Icons;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class ListHeadButton : ComponentBase
{
    /// <summary>
    /// The name of the cascading value that a list puts around the actions in its head. The value says whether the list
    /// sits beside an open item.
    /// </summary>
    public const string BesideDetailsValue = "list-beside-details";

    /// <summary>
    /// What the action is called: the button's text, or the tooltip and accessible name of an icon button.
    /// </summary>
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    [Parameter] public string Icon { get; set; } = LembosIcons.Ui.Add;

    [Parameter] public bool Disabled { get; set; }

    [Parameter] public EventCallback OnClick { get; set; }

    /// <summary>Whether the list is the narrow column beside an open item. The list provides the value.</summary>
    [CascadingParameter(Name = BesideDetailsValue)] public bool BesideDetails { get; set; }
}
