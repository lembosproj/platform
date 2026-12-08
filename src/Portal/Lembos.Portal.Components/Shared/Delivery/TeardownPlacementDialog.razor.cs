using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Delivery;

public partial class TeardownPlacementDialog : ComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    /// <summary>The placement to take away: the workload instance, which the teardown names.</summary>
    [Parameter, EditorRequired] public Guid InstanceId { get; set; }

    /// <summary><c>Component</c> or <c>Resource</c>, as the placement says it.</summary>
    [Parameter, EditorRequired] public string SubjectType { get; set; } = "";

    [Parameter, EditorRequired] public string SubjectName { get; set; } = "";

    [Parameter] public string? EnvironmentName { get; set; }

    [Parameter, EditorRequired] public string SlotName { get; set; } = "";

    /// <summary>Called with the id of the teardown workflow that the sheet made, so the page can open it.</summary>
    [Parameter] public Action<Guid>? OnMade { get; set; }

    private string? _reason;

    private bool IsResource => string.Equals(SubjectType, "resource", StringComparison.OrdinalIgnoreCase);

    private string Place => $"{EnvironmentName ?? "its environment"} · {SlotName}";

    /// <summary>
    /// Asks for the teardown workflow. A refusal comes back in the server's words: a resource its retention protects,
    /// a component that depends on it, other work at the placement, or decommission policy that blocks it.
    /// </summary>
    private async Task<MutationOutcome> Submit()
    {
        var result = await Orchestrator.TearDownWorkloadInstance.ExecuteAsync(
            new TearDownWorkloadInstanceInput { Id = InstanceId, Reason = _reason!.Trim() });

        if (result.Data?.TearDownWorkloadInstance?.Workflow?.Id is { } workflowId)
            OnMade?.Invoke(workflowId);

        return MutationOutcome.From(result, data => data.TearDownWorkloadInstance);
    }
}
