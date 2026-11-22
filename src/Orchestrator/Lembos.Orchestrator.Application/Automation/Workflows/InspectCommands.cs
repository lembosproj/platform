using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Makes the inspect that a draft level's reading was asked for (ADR018). The inspect is laid out from the level as it
/// is now, and the import that was asked for is carried into its steps. Null when no inspect is made.
/// </summary>
/// <remarks>
/// <para>
/// <b>One inspect at a time per level</b>, by the same rule that checks follow. While one runs, the ask waits, and it
/// is sent again when the inspect ends. An ask that the latest inspect was made for belongs to that inspect, and it is
/// never read twice.
/// </para>
/// <para>
/// <b>Nothing to read, nothing made:</b> a version that was removed or published, or that names no source at the level.
/// The ask is closed, so it never reads as a reading that is still coming.
/// </para>
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record StartInspectCommand(Guid SourceInterfaceId) : ICommand<StartInspectCommand, Guid?>;

internal sealed class StartInspectCommandHandler(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    ISourceInterfaceRepository observations,
    IBlueprintRepository blueprints,
    ICurrentPrincipal principal) : IRequestHandler<StartInspectCommand, ValueTask<Guid?>>
{
    public async ValueTask<Guid?> Handle(StartInspectCommand request, CancellationToken cancellationToken)
    {
        if (await observations.GetByIdAsync(request.SourceInterfaceId, cancellationToken) is not { } observation)
            return null;

        var latest = await workflows.GetLatestAsync(observation.ToRef(), cancellationToken);

        if (latest is { IsRunning: true }
            || observation.ReadRequestedAt is not { } askedAt
            || !Workflow.Waits(askedAt, latest))
            return null;

        var version = (await blueprints.GetAsync(observation.BlueprintId, cancellationToken))
            ?.FindVersion(observation.BlueprintVersionId);

        if (version is not { Status: VersionStatus.Draft } || version.ToolAt(observation.Level) is not { Source: not null } tool)
        {
            observation.CloseReadRequests(askedAt);
            observations.Update(observation);
            return null;
        }

        var inspect = InspectWorkflow.For(observation, tool, principal.PrincipalId);
        workflows.Add(inspect);

        var execution = new GroupExecution(inspect, inspect.LatestAttempt!, inspect.Groups.Single(), principal.PrincipalId);

        if (inspect.ImportInactive is { } why)
            execution.MarkStepInactive(InspectWorkflow.StepKeys.Import, why, principal.PrincipalId);

        executions.Add(execution);
        return inspect.Id;
    }
}

/// <summary>
/// Makes a draft level's inspect, in this service: the work only reads this service's own state and decides.
/// </summary>
internal sealed class StartInspectTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.StartInspect;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (StartInspectRequest)argument;

        acting.TurnOn();

        await mediator.Send(new StartInspectCommand(request.SourceInterfaceId), cancellationToken);
    }
}

/// <summary>
/// Asks for a draft level's source to be read: the level's source interface is made if there is none yet.
/// </summary>
internal static class SourceReadingRequester
{
    public static async ValueTask RequestAsync(
        ISourceInterfaceRepository observations,
        BlueprintVersion version,
        EnvironmentLevel? level,
        Guid? actorId,
        CancellationToken ct)
    {
        if (await observations.GetAsync(version.Id, level, ct) is { } observation)
        {
            observation.RequestReading(actorId);
            observations.Update(observation);
            return;
        }

        observation = SourceInterface.Observe(version.BlueprintId, version.Id, level, actorId);
        observation.RequestReading(actorId);
        observations.Add(observation);
    }
}
