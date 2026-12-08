using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Workflows;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Workspace.Components.Dialogs;

public partial class PlacementDeployments : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Inject] private IDialogService Dialogs { get; set; } = null!;

    /// <summary>The placement: the workload instance whose deployments are listed.</summary>
    [Parameter, EditorRequired] public Guid InstanceId { get; set; }

    private IReadOnlyList<IPlacementDeploymentFields> _deployments = [];

    /// <summary>The placement's slot, which the confirmation names.</summary>
    private string _slot = string.Empty;

    private bool _busy = true;

    private string? _error;

    /// <summary>Whether the server knows no such placement, such as one torn down since the link was made.</summary>
    private bool _gone;

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        _busy = true;
        _error = null;

        var result = await Orchestrator.GetPlacementDeployments.ExecuteAsync(InstanceId);

        if (result.IsErrorResult())
        {
            _error = result.Errors[0].Message;
        }
        else
        {
            var instance = result.Data?.WorkloadInstance;

            _gone = instance is null;
            _deployments = instance is null ? [] : [.. instance.Deployments];
            _slot = instance?.SlotName ?? string.Empty;
        }

        _busy = false;
    }

    /// <summary>
    /// The work that made a deployment, in a word or two: its type, and its attempt when it is not the first.
    /// </summary>
    private static string MadeBy(IGroupExecutionSummaryFields work) =>
        WorkflowPresentation.TypeLabel(work.WorkflowType) + (work.Attempt > 1 ? $", attempt {work.Attempt}" : null);

    /// <summary>
    /// Asks the server to return the placement to <paramref name="deployment"/>, named by what made it. On success the
    /// sheet closes with the release workflow the server made, so the page can open it.
    /// </summary>
    /// <remarks>
    /// Confirmed first, as every action with consequences is. The confirmation shows the server's refusal and stays
    /// open, so a refused rollback does not close this sheet.
    /// </remarks>
    private async Task RollBackAsync(IPlacementDeploymentFields deployment)
    {
        if (deployment.GroupExecutionId is not { } madeBy)
            return;

        Guid? workflowId = null;
        var build = deployment.Artifact?.Coordinate ?? "the build it ran";

        var confirm = await Dialogs.ShowAsync<ConfirmDialog>(
            $"Roll back slot {_slot} to this deployment?",
            new DialogParameters<ConfirmDialog>
            {
                {
                    d => d.Message,
                    $"This deploys {build} again in slot {_slot}, with the spec version it ran with, so its configuration "
                    + "goes back too. Once this finishes, the deployment that stands there now reads as rolled back."
                },
                {
                    d => d.Consequence,
                    "It runs as a release workflow. Policy is asked first, then the change is planned, and it waits for "
                    + "the approvals that policy asks for. Nothing changes until it applies."
                },
                { d => d.ConfirmLabel, "Roll back" },
                { d => d.ConfirmColor, Color.Warning },
                { d => d.SuccessMessage, "Rollback asked for. The Activity tab shows how it goes." },
                {
                    d => d.OnConfirm,
                    async () =>
                    {
                        var result = await Orchestrator.RollBackToDeployment.ExecuteAsync(
                            new RollBackToDeploymentInput { InstanceId = InstanceId, MadeById = madeBy });
                        workflowId = result.Data?.RollBackToDeployment?.Workflow?.Id;
                        return MutationOutcome.From(result, data => data.RollBackToDeployment);
                    }
                }
            },
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await confirm.Result is not { Canceled: false })
            return;

        if (workflowId is { } opened)
            Dialog.Close(DialogResult.Ok(opened));
        else
            await LoadAsync();
    }
}
