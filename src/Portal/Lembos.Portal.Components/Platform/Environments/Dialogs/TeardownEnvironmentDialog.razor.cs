using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class TeardownEnvironmentDialog : ComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }

    [Parameter, EditorRequired] public string QualifiedName { get; set; } = "";

    /// <summary>The slots that still exist. Each one is drained and torn down before the foundation.</summary>
    [Parameter] public IReadOnlyList<string> Slots { get; set; } = [];

    [Parameter] public bool IsProduction { get; set; }

    /// <summary>Receives the id of the teardown workflow that the sheet made, so the page can open it.</summary>
    [Parameter] public Action<Guid>? OnMade { get; set; }

    private const string ReasonField = "Reason";

    /// <summary>The longest reason the server takes.</summary>
    private const int MaxReasonLength = 500;

    private string? _reason;
    private string? _typed;

    private bool CanSubmit => !string.IsNullOrWhiteSpace(_reason) && _typed == QualifiedName;

    private async Task<MutationOutcome> Submit()
    {
        var result = await Orchestrator.TearDownEnvironment.ExecuteAsync(
            new TearDownEnvironmentInput { Id = EnvironmentId, Reason = _reason!.Trim() });

        if (result.Data?.TearDownEnvironment?.Workflow?.Id is { } made)
            OnMade?.Invoke(made);

        return MutationOutcome.From(result, data => data.TearDownEnvironment);
    }
}
