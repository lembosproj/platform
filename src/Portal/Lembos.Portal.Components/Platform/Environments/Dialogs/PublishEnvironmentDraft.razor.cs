using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

/// <summary>One row of the sheet's table: the foundation or a slot, and what publishing does to it.</summary>
/// <param name="SlotName">The slot; null for the foundation.</param>
public sealed record LevelRowView(string? SlotName, LevelConsequence Consequence, string Detail)
{
    public string Name => SlotName ?? "Foundation";
}

public partial class PublishEnvironmentDraft : LembosComponentBase
{
    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }

    [Parameter, EditorRequired] public Guid VersionId { get; set; }

    [Parameter] public string VersionTag { get; set; } = string.Empty;

    private IGetEnvironmentVersionImpact_EnvironmentVersionImpact? _impact;
    private string? _problem;

    // ── The preview ──

    /// <summary>
    /// The preview that the sheet shows: the draft's current preview, or one that the sheet asked for when it opened,
    /// where there was none.
    /// </summary>
    private Guid? _previewId;

    private IWorkflowDetailFields? _preview;
    private string? _previewProblem;

    /// <summary>True while the sheet asks for a preview or asks it to stop.</summary>
    private bool _acting;

    protected override async Task OnInitializedAsync()
    {
        var result = await Orchestrator.GetEnvironmentVersionImpact.ExecuteAsync(EnvironmentId, VersionId, ComponentCancellationToken);

        if (result.IsErrorResult())
        {
            _problem = result.Errors[0].Message;
            return;
        }

        _impact = result.Data?.EnvironmentVersionImpact;
        await OpenPreviewAsync();
    }

    /// <summary>
    /// Opens the draft's preview as it is now: the preview that the server says is still current for the draft.
    /// Otherwise it asks for a new one, where the server says there is something built to plan and the reader may ask.
    /// The server answers a second request with the preview that is already planning or planned, so opening the sheet
    /// twice never plans twice.
    /// </summary>
    private async Task OpenPreviewAsync()
    {
        if (_impact is not { } impact)
            return;

        if (impact.Preview is { IsCurrent: true } current)
            await ShowPreviewAsync(current.WorkflowId);
        else if (impact.PreviewLevels.Count > 0 && await HoldsAsync(PermissionNames.AutomationWorkflowsWrite))
            await AskAsync();
    }

    private async Task AskAsync()
    {
        _acting = true;
        _previewProblem = null;

        try
        {
            var result = await Orchestrator.PreviewDraftVersion.ExecuteAsync(
                new PreviewDraftVersionInput { EnvironmentId = EnvironmentId, VersionId = VersionId },
                ComponentCancellationToken);

            var outcome = MutationOutcome.From(result, data => data.PreviewDraftVersion);

            if (!outcome.Succeeded)
            {
                _previewProblem = outcome.Message ?? "The preview could not be started.";
                return;
            }

            if (result.Data?.PreviewDraftVersion?.Workflow?.Id is { } id)
                await ShowPreviewAsync(id);
        }
        finally
        {
            _acting = false;
        }
    }

    private async Task ShowPreviewAsync(Guid id)
    {
        _previewId = id;
        Follow(id);
        await ReadPreviewAsync();
    }

    private async Task ReadPreviewAsync()
    {
        if (_previewId is not { } id)
            return;

        var result = await Orchestrator.GetWorkflowDetails.ExecuteAsync(id, null, ComponentCancellationToken);

        if (result.IsErrorResult())
        {
            _previewProblem = result.Errors[0].Message;
            return;
        }

        _preview = result.Data?.Workflow;
    }

    /// <summary>The sheet reads the preview again as it progresses, so its levels fill in as each one plans.</summary>
    protected override Task OnActivitySettledAsync() => ReadPreviewAsync();

    /// <summary>Stops the preview, so the draft it holds can be changed or published again.</summary>
    private async Task CancelPreviewAsync()
    {
        if (_previewId is not { } id)
            return;

        _acting = true;
        _previewProblem = null;

        try
        {
            var outcome = MutationOutcome.From(await Orchestrator.CancelDraftVersionPreview.ExecuteAsync(
                new CancelDraftVersionPreviewInput { Id = id }, ComponentCancellationToken), data => data.CancelDraftVersionPreview);

            if (!outcome.Succeeded)
                _previewProblem = outcome.Message ?? "The preview could not be cancelled.";

            await ReadPreviewAsync();
        }
        finally
        {
            _acting = false;
        }
    }

    /// <summary>
    /// Opens the preview on the Activity tab and closes this sheet first. A link alone would change the address under
    /// the sheet, and the sheet would stay open over the preview it points to.
    /// </summary>
    private void OpenInActivity()
    {
        Dialog.Close();
        Navigation.NavigateTo(EnvironmentLinks.Workflow(EnvironmentId, _previewId!.Value));
    }

    /// <summary>
    /// Whether the preview is still planning. Meanwhile the server keeps the draft as it is, so publishing waits too
    /// rather than being refused.
    /// </summary>
    private bool Planning =>
        (_acting && _preview is null)
        || (_previewId is not null && (_preview is null || _preview.Status == AttemptStatus.Running));

    private async Task<MutationOutcome> PublishAsync() =>
        MutationOutcome.From(await Orchestrator.PublishEnvironmentDraft.ExecuteAsync(
            new PublishEnvironmentDraftInput { Id = EnvironmentId, VersionId = VersionId }), data => data.PublishEnvironmentDraft);

    /// <summary>Publish and rebuild, where the server says the environment is torn down and can be rebuilt.</summary>
    private Func<Task<MutationOutcome>>? Rebuilds => _impact?.Rebuild is { Refusal: null } ? PublishAndRebuildAsync : null;

    /// <summary>
    /// Publishes over a torn-down environment and builds it again with the version, in one request, so the version's
    /// own build lays out the foundation and the slots its teardown took (ADR012).
    /// </summary>
    private async Task<MutationOutcome> PublishAndRebuildAsync() =>
        MutationOutcome.From(await Orchestrator.PublishEnvironmentDraft.ExecuteAsync(
            new PublishEnvironmentDraftInput { Id = EnvironmentId, VersionId = VersionId, Rebuild = true }),
            data => data.PublishEnvironmentDraft);

    // ── The levels ──

    /// <summary>
    /// The foundation first, then every slot, in the order the server listed them.
    /// </summary>
    private static IReadOnlyList<LevelRowView> Rows(IGetEnvironmentVersionImpact_EnvironmentVersionImpact impact) =>
    [
        new LevelRowView(null, impact.Foundation.Consequence, impact.Foundation.Detail),
        .. impact.Slots.Select(slot => new LevelRowView(slot.SlotName, slot.Consequence, slot.Detail))
    ];

    /// <summary>
    /// What the preview did at a row's level: the execution of the foundation's group or of the slot's group. The group
    /// is found by what it acts on.
    /// </summary>
    private IWorkflowExecutionFields? ExecutionAt(LevelRowView row)
    {
        if (_preview is not { } preview)
            return null;

        var group = preview.Groups.OfType<IInstanceStepGroupFields>().FirstOrDefault(group => row.SlotName is null
            ? group.InstanceType == InstanceType.Foundation
            : group.InstanceType == InstanceType.Slot && group.SlotName == row.SlotName);

        return group is IWorkflowGroupFields { Key: var key }
            ? preview.Executions.Cast<IWorkflowExecutionFields>().FirstOrDefault(execution => execution.GroupKey == key)
            : null;
    }

    /// <summary>The step that planned a level: Terraform's plan, or a chart's diff.</summary>
    private static IWorkflowStepFields? PlanOf(IWorkflowExecutionFields? execution) =>
        execution?.Steps.Cast<IWorkflowStepFields>().FirstOrDefault(step => step.Type is WorkflowStepType.Plan or WorkflowStepType.Diff);

    /// <summary>
    /// Whether a preview plans a row's level, so the row shows that it waits for one. This is true where the server
    /// says so, or where the preview already has an execution at that level.
    /// </summary>
    private bool Previewed(LevelRowView row) =>
        _impact?.PreviewLevels.Any(level => row.SlotName is null
            ? level.Level == InstanceType.Foundation
            : level.Level == InstanceType.Slot && level.SlotName == row.SlotName) == true
        || ExecutionAt(row) is not null;

    private static Severity SeverityOf(ImpactSeverity severity) => severity switch
    {
        ImpactSeverity.Blocking => Severity.Error,
        ImpactSeverity.Caution => Severity.Warning,
        _ => Severity.Info
    };

    private static Color ColourOf(LevelConsequence consequence) => consequence switch
    {
        LevelConsequence.Created => Color.Success,
        LevelConsequence.Reconfigured => Color.Warning,
        LevelConsequence.Undeclared => Color.Error,
        LevelConsequence.Dropped => Color.Warning,
        LevelConsequence.Reordered => Color.Info,
        _ => Color.Default
    };
}
