using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class SectionPicker : ComponentBase
{
    [Parameter, EditorRequired] public IReadOnlyList<SectionOption> Options { get; set; } = [];

    /// <summary>The open section's index in <see cref="Options"/>.</summary>
    [Parameter] public int Selected { get; set; }

    [Parameter] public EventCallback<int> SelectedChanged { get; set; }

    /// <summary>What the sections are, for the button's accessible name: "Section", "Type".</summary>
    [Parameter] public string Label { get; set; } = "Section";

    /// <summary>Whether the menu is open, for <c>aria-expanded</c>.</summary>
    private bool _open;

    private SectionOption? Current => Selected >= 0 && Selected < Options.Count ? Options[Selected] : null;
}
