using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class PreviewComparisonDialog : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;

    [Parameter, EditorRequired] public IPreviewComparisonFields Comparison { get; set; } = null!;

    /// <summary>
    /// The workflow whose details opened this dialog. Its side is already on screen, so the dialog does not open it
    /// again.
    /// </summary>
    [Parameter] public Guid ShownId { get; set; }

    /// <summary>
    /// Closes with the workflow to open. The details that opened this dialog then show that workflow.
    /// </summary>
    private void Open(Guid workflowId) => Dialog.Close(DialogResult.Ok(workflowId));

    /// <summary>A level as the environment's page names it: its foundation, or a slot by its name.</summary>
    internal static string LevelName(ILevelComparisonFields level) =>
        level.InstanceType == InstanceType.Foundation ? "Foundation" : $"Slot {level.SlotName}";
}
