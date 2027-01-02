using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

/// <remarks>A mutation that returns the instance re-reads it by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class WorkloadInstanceMutations
{
    [Operation<RecordWorkloadInstanceHealthCommand>]
    public static Task<WorkloadInstancePayload> RecordWorkloadInstanceHealthAsync(
        RecordWorkloadInstanceHealthCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordWorkloadInstanceHealthCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, WorkloadInstancePayload.Of, WorkloadInstancePayload.Refused);

    private static async Task<WorkloadInstanceModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWorkloadInstanceByIdQuery, WorkloadInstanceModel?>(new GetWorkloadInstanceByIdQuery(id), cancellationToken);

    /// <summary>
    /// Returns a component's instance to an earlier deployment. A release workflow deploys that deployment's build and
    /// spec version again, and ends the current deployment as rolled back. Returns the release workflow.
    /// </summary>
    [Operation<RollBackToDeploymentCommand>]
    public static Task<WorkflowPayload> RollBackToDeploymentAsync(
        RollBackToDeploymentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<RollBackToDeploymentCommand, Guid>(input, cancellationToken);

            return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
        }, WorkflowPayload.Of, WorkflowPayload.Refused);

    /// <summary>
    /// Redeploys the spec version in force at one placement, and for a component the same build. It makes no new version.
    /// It puts back what changed outside Lembos, and makes again what was deleted or torn down. It is refused while the
    /// version in force has not been released there, and while releases into the environment are frozen or suspended.
    /// Returns the release workflow.
    /// </summary>
    [Operation<RedeployInstanceCommand>]
    public static Task<WorkflowPayload> RedeployInstanceAsync(
        RedeployInstanceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<RedeployInstanceCommand, Guid>(input, cancellationToken);

            return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
        }, WorkflowPayload.Of, WorkflowPayload.Refused);

    /// <summary>
    /// Tears down a component's or a resource's placement in one slot. A teardown workflow destroys what is
    /// deployed there and ends the placement. It is refused while a resource's retention protects it, delayed by the
    /// grace period the resource declares, and held for the people that decommission policy asks for. Returns the
    /// teardown workflow.
    /// </summary>
    [Operation<TearDownWorkloadInstanceCommand>]
    public static Task<WorkflowPayload> TearDownWorkloadInstanceAsync(
        TearDownWorkloadInstanceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<TearDownWorkloadInstanceCommand, Guid>(input, cancellationToken);

            return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
        }, WorkflowPayload.Of, WorkflowPayload.Refused);

    /// <summary>
    /// Starts a drift check, which changes nothing: is what is deployed at a component's or a resource's placement
    /// still what its tool left there? Refused while other work holds the placement. Returns the drift check.
    /// </summary>
    [Operation<RequestDriftCheckCommand>]
    public static Task<WorkflowPayload> RequestDriftCheckAsync(
        RequestDriftCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<RequestDriftCheckCommand, Guid>(input, cancellationToken);

            return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
        }, WorkflowPayload.Of, WorkflowPayload.Refused);

    /// <summary>Keeps a placement whose teardown ended without removing it. The payload's id is the placement's.</summary>
    [Operation<KeepPlacementCommand>]
    public static Task<IdPayload> KeepPlacementAsync(
        KeepPlacementCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<KeepPlacementCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);
}

public sealed record WorkloadInstancePayload(WorkloadInstanceModel? WorkloadInstance, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static WorkloadInstancePayload Of(WorkloadInstanceModel? workloadInstance) => new(workloadInstance, []);

    internal static WorkloadInstancePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
