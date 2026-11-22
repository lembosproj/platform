using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Workflows.Checks;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Inspection;

public static class InspectActivityNames
{
    public const string Route = "inspect-route";
    public const string Read = "inspect-read";
}

/// <summary>Reads an inspect's attempt and version, and names the fleet that reads the level.</summary>
/// <remarks>
/// The fleet is the one whose tool applies the level, because only that fleet proves the fetch a tool step would make.
/// It reads on its check queue, as a check does, so it takes none of the tool queue's slots (ADR018).
/// </remarks>
internal sealed class InspectRouting(IOrchestratorInternalClient orchestrator)
{
    /// <summary>The attempt's steps and where to read; null when it is gone, ended, or not an inspect's.</summary>
    [Activity(InspectActivityNames.Route)]
    public async Task<InspectContext?> RouteAsync(InspectRequest request)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        var read = await orchestrator.GetWorkflowAttempt.ExecuteAsync(request.WorkflowId, request.Attempt, ct);
        read.EnsureNoErrors();

        if (read.Data?.WorkflowAttempt is not { } workflow
            || !workflow.Attempts.Any(attempt => attempt.Sequence == request.Attempt && attempt.Status == AttemptStatus.Running)
            || Inspected(workflow) is not var (versionId, level))
            return null;

        List<WorkflowStep> steps =
        [
            .. workflow.Executions.SelectMany(execution => execution.Steps.Select(step =>
                new WorkflowStep(request.WorkflowId, request.Attempt, execution.Id, execution.GroupKey, step.StepKey)))
        ];

        var version = (await orchestrator.ReadVersionAsync(versionId, ct))?.Version;
        var slot = BlueprintTools.IsSlot(level);

        return InspectReasons.Unread(version, slot) is { } why
            ? new InspectContext(steps, versionId, level, TaskQueue: null, why)
            : new InspectContext(
                steps, versionId, level, ConnectionCheckRouting.QueueFor(BlueprintTools.TypeAt(version!, slot)));
    }

    /// <summary>The version and the level an inspect reads; null for a workflow of any other type.</summary>
    private static (Guid VersionId, string? Level)? Inspected(IGetWorkflowAttempt_WorkflowAttempt workflow) => workflow switch
    {
        IGetWorkflowAttempt_WorkflowAttempt_InspectModuleWorkflow module => (module.BlueprintVersionId, module.Level),
        IGetWorkflowAttempt_WorkflowAttempt_InspectChartWorkflow chart => (chart.BlueprintVersionId, chart.Level),
        _ => null
    };
}
