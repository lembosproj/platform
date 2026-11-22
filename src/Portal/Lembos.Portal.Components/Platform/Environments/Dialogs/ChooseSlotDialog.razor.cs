using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class ChooseSlotDialog : ComponentBase
{
    /// <summary>The slots that may be torn down, by name, in the environment's order.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<string> Slots { get; set; } = [];

    /// <summary>
    /// Receives the chosen slot when Continue is pressed, so the page opens that slot's teardown sheet.
    /// </summary>
    [Parameter, EditorRequired] public Action<string> OnChosen { get; set; } = null!;

    private string? _slot;

    private Task<MutationOutcome> Submit()
    {
        OnChosen(_slot!);
        return Task.FromResult(MutationOutcome.Ok);
    }
}
