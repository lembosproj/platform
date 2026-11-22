using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class ViewChoice : ComponentBase
{
    /// <summary>The views, by the word each is shown as.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<string> Options { get; set; } = [];

    /// <summary>The view shown now.</summary>
    [Parameter, EditorRequired] public string Chosen { get; set; } = string.Empty;

    [Parameter] public EventCallback<string> ChosenChanged { get; set; }

    /// <summary>What the choice is about, for a screen reader: "What to show".</summary>
    [Parameter] public string Label { get; set; } = "What to show";

    private Task Choose(string option) => option == Chosen ? Task.CompletedTask : ChosenChanged.InvokeAsync(option);
}
