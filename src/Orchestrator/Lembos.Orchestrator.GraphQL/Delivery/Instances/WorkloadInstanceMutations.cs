using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

/// <remarks>A mutation that returns the instance re-reads it by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class WorkloadInstanceMutations
{
    [Operation<RecordWorkloadInstanceHealthCommand>]
    public static async Task<WorkloadInstanceModel?> RecordWorkloadInstanceHealthAsync(
        RecordWorkloadInstanceHealthCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordWorkloadInstanceHealthCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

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
    public static async Task<WorkflowDto?> RollBackToDeploymentAsync(
        RollBackToDeploymentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<RollBackToDeploymentCommand, Guid>(input, cancellationToken);

        return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
    }

    /// <summary>
    /// Tears down a component's or a resource's placement in one slot. A teardown workflow destroys what is
    /// deployed there and ends the placement. It is refused while a resource's retention protects it, delayed by the
    /// grace period the resource declares, and held for the people that decommission policy asks for. Returns the
    /// teardown workflow.
    /// </summary>
    [Operation<TearDownWorkloadInstanceCommand>]
    public static async Task<WorkflowDto?> TearDownWorkloadInstanceAsync(
        TearDownWorkloadInstanceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<TearDownWorkloadInstanceCommand, Guid>(input, cancellationToken);

        return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
    }

    /// <summary>
    /// Starts a drift check, which changes nothing: is what is deployed at a component's or a resource's placement
    /// still what its tool left there? Refused while other work holds the placement. Returns the drift check.
    /// </summary>
    [Operation<RequestDriftCheckCommand>]
    public static async Task<WorkflowDto?> RequestDriftCheckAsync(
        RequestDriftCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<RequestDriftCheckCommand, Guid>(input, cancellationToken);

        return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
    }

    /// <summary>Keeps a placement whose teardown ended without removing it. Returns the placement's id.</summary>
    [Operation<KeepPlacementCommand>]
    public static async Task<Guid> KeepPlacementAsync(
        KeepPlacementCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<KeepPlacementCommand, Guid>(input, cancellationToken);
}
