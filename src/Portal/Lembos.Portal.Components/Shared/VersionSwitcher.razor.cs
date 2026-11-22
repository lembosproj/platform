using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class VersionSwitcher : ComponentBase
{
    [Parameter, EditorRequired] public IReadOnlyList<SwitchOption<string>> Options { get; set; } = [];

    /// <summary>The version the page has in view, whether or not it is open beside the list.</summary>
    [Parameter] public string? Selected { get; set; }

    [Parameter] public EventCallback<string> SelectedChanged { get; set; }

    /// <summary>
    /// Whether a version is open beside the list. When this is off, the versions are shown as a table, which is what
    /// the tab opens on unless the address names a version.
    /// </summary>
    [Parameter] public bool Open { get; set; }

    /// <summary>Back to the table of versions.</summary>
    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>What the list is called at its head.</summary>
    [Parameter] public string Label { get; set; } = "Versions";

    /// <summary>
    /// The first column's heading: what each row is. The slots of an environment use the same workspace.
    /// </summary>
    [Parameter] public string NameColumn { get; set; } = "Version";

    /// <summary>What closing the open row goes back to.</summary>
    [Parameter] public string BackLabel { get; set; } = "Back to every version";

    /// <summary>
    /// What acts on the set, not on one version, such as making a new one. Shown at the head of the list.
    /// </summary>
    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>The content of the open version.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    private readonly SheetSlideIn _slideIn = new();

    protected override void OnParametersSet() => _slideIn.Saw(Open);
}
