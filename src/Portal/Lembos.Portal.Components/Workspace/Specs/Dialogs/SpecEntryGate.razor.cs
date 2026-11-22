using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Workspace.Specs.Dialogs;

public partial class SpecEntryGate : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = null!;

    /// <summary>What the gate asks, as the server works it out.</summary>
    [Parameter, EditorRequired] public IEntryGateFields Gate { get; set; } = null!;

    [Parameter, EditorRequired] public string EnvironmentName { get; set; } = string.Empty;

    [Parameter] public bool IsResource { get; set; }

    private string Subject => IsResource ? "resource" : "component";

    private IEnumerable<IGatePolicyFields> Policies => Gate.Policies;

    private void Close() => MudDialog.Close();
}
