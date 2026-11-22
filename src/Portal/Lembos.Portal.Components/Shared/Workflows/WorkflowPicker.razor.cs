using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class WorkflowPicker
{
    /// <summary>Whether the choices under it are shown.</summary>
    [Parameter] public bool Expanded { get; set; }

    [Parameter] public EventCallback OnToggle { get; set; }

    /// <summary>The id of the element holding the choices.</summary>
    [Parameter, EditorRequired] public string Controls { get; set; } = null!;

    /// <summary>What a screen reader says the button opens, since what it shows is only what is picked.</summary>
    [Parameter, EditorRequired] public string Label { get; set; } = null!;

    [Parameter] public RenderFragment? ChildContent { get; set; }
}
