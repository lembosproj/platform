using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// What to do about the resources the latest work at an instance found standing outside its tool's state: that work,
/// to retry, and a next step for each resource (ADR012). The same steps its run's page shows. Null where there is
/// nothing to do: the latest work succeeded, cannot be retried, found nothing outside its state, or may not be read.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetInstanceNextStepsQuery(Guid InstanceId) : IQuery<GetInstanceNextStepsQuery, InstanceNextStepsDto?>;

/// <param name="WorkflowId">The work a retry opens the next attempt of.</param>
/// <param name="Steps">The next step for each resource this instance's group found standing outside its state.</param>
public sealed record InstanceNextStepsDto(Guid WorkflowId, IReadOnlyList<NextStepDto> Steps);

internal sealed class GetInstanceNextStepsQueryHandler(
    IGroupExecutionReader executions,
    IWorkflowReader workflows,
    WorkflowDetailReader details,
    ActivitySubjectResolver subjects) : IRequestHandler<GetInstanceNextStepsQuery, ValueTask<InstanceNextStepsDto?>>
{
    public async ValueTask<InstanceNextStepsDto?> Handle(GetInstanceNextStepsQuery request, CancellationToken cancellationToken)
    {
        // Work still open at the instance comes first: until it ends, there is no failure to act on.
        if ((await executions.ListOpenAtAsync(request.InstanceId, cancellationToken)).Count > 0)
            return null;

        var latest = (await executions.ListEndedAtAsync(request.InstanceId, cancellationToken)).MaxBy(execution => execution.EndedAt);

        if (latest is null
            || await workflows.GetAsync(latest.WorkflowId, cancellationToken) is not { } workflow
            || !subjects.MayRead(workflow)
            || workflow.LatestAttempt?.Sequence != latest.Attempt
            || await details.ReadAsync(workflow, attempt: null, cancellationToken) is not { NextSteps.Count: > 0 } read)
        {
            return null;
        }

        var steps = read.NextSteps.Where(step => step.GroupKey == latest.GroupKey).ToList();
        return steps.Count > 0 ? new InstanceNextStepsDto(workflow.Id, steps) : null;
    }
}
