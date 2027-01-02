using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// The one next step for a component's or a resource's placement: what it is, what it does, why, and whether people
/// must approve it (ADR012). Null where there is nothing to do: work is open there, or it stands as Lembos left it.
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetInstanceNextStepQuery(Guid InstanceId) : IQuery<GetInstanceNextStepQuery, NextStepAdviceDto?>;

internal sealed class GetInstanceNextStepQueryHandler(NextStepReader nextSteps)
    : IRequestHandler<GetInstanceNextStepQuery, ValueTask<NextStepAdviceDto?>>
{
    public ValueTask<NextStepAdviceDto?> Handle(GetInstanceNextStepQuery request, CancellationToken cancellationToken) =>
        nextSteps.OfInstanceAsync(request.InstanceId, cancellationToken);
}

/// <summary>
/// The resources that the latest work at a placement found standing outside its tool's state, with the work to retry.
/// Null where it found none.
/// </summary>
/// <remarks>The older form of <see cref="GetInstanceNextStepQuery"/>, for clients that read it. Both are one rule.</remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetInstanceNextStepsQuery(Guid InstanceId) : IQuery<GetInstanceNextStepsQuery, InstanceNextStepsDto?>;

/// <param name="WorkflowId">The work a retry opens the next attempt of.</param>
/// <param name="Steps">The next step for each resource this instance's group found standing outside its state.</param>
public sealed record InstanceNextStepsDto(Guid WorkflowId, IReadOnlyList<NextStepDto> Steps);

internal sealed class GetInstanceNextStepsQueryHandler(NextStepReader nextSteps)
    : IRequestHandler<GetInstanceNextStepsQuery, ValueTask<InstanceNextStepsDto?>>
{
    public async ValueTask<InstanceNextStepsDto?> Handle(GetInstanceNextStepsQuery request, CancellationToken cancellationToken) =>
        await nextSteps.OfInstanceAsync(request.InstanceId, cancellationToken) is { WorkflowId: { } workflowId, Resources.Count: > 0 } step
            ? new InstanceNextStepsDto(workflowId, step.Resources)
            : null;
}
