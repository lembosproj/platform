using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

/// <remarks>
/// A mutation that returns the instance re-reads it by the input's id (see ADR009). The realisation field takes an
/// environment and a slot name, not a version. The pin comes from what the environment has published, because a
/// caller who names it could record a realisation the environment never declared, and environment drift is judged
/// against that pin.
/// </remarks>
[MutationType]
public static partial class EnvironmentInstanceMutations
{
    /// <summary>
    /// Stops new placements in a slot of an environment. What is deployed there keeps running and stays current. It
    /// builds nothing, so it publishes no version and starts no release.
    /// </summary>
    [Operation<CordonSlotCommand>]
    public static async Task<SlotInstanceModel?> CordonSlotAsync(
        CordonSlotCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CordonSlotCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    /// <summary>Returns a cordoned or draining slot to schedulable.</summary>
    [Operation<UncordonSlotCommand>]
    public static async Task<SlotInstanceModel?> UncordonSlotAsync(
        UncordonSlotCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<UncordonSlotCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    /// <summary>
    /// Empties a slot. A drain workflow waits for what is deployed there to leave and then, unless the slot is kept,
    /// tears it down. It moves nothing for the owners: <c>slotDrainPlan</c> shows what emptying it takes. When the slot
    /// is drained again while it waits, only the deadline moves. Returns the drain workflow.
    /// </summary>
    [Operation<DrainSlotCommand>]
    public static async Task<WorkflowDto?> DrainSlotAsync(
        DrainSlotCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<DrainSlotCommand, Guid>(input, cancellationToken);
        return await mediator.SendAsync<GetDrainWorkflowQuery, WorkflowDto?>(new GetDrainWorkflowQuery(id), cancellationToken);
    }

    [Operation<RealiseEnvironmentSlotCommand>]
    public static async Task<SlotInstanceModel?> RealiseEnvironmentSlotAsync(
        RealiseEnvironmentSlotCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<RealiseEnvironmentSlotCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    /// <summary>Re-resolves a realisation against its environment's current effective version.</summary>
    [Operation<SetEnvironmentInstanceDesiredStateCommand>]
    public static async Task<SlotInstanceModel?> SetEnvironmentInstanceDesiredStateAsync(
        SetEnvironmentInstanceDesiredStateCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentInstanceDesiredStateCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<BindEnvironmentInstanceTargetCommand>]
    public static async Task<SlotInstanceModel?> BindEnvironmentInstanceTargetAsync(
        BindEnvironmentInstanceTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<BindEnvironmentInstanceTargetCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RecordEnvironmentInstanceObservedStateCommand>]
    public static async Task<SlotInstanceModel?> RecordEnvironmentInstanceObservedStateAsync(
        RecordEnvironmentInstanceObservedStateCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordEnvironmentInstanceObservedStateCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RecordEnvironmentInstanceHealthCommand>]
    public static async Task<SlotInstanceModel?> RecordEnvironmentInstanceHealthAsync(
        RecordEnvironmentInstanceHealthCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordEnvironmentInstanceHealthCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Brings a torn-down slot back, built from the version in force.</summary>
    [Operation<RecreateEnvironmentInstanceCommand>]
    public static async Task<SlotInstanceModel?> RecreateEnvironmentInstanceAsync(
        RecreateEnvironmentInstanceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecreateEnvironmentInstanceCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    private static async Task<SlotInstanceModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentInstanceByIdQuery, SlotInstanceModel?>(
            new GetEnvironmentInstanceByIdQuery(id), cancellationToken);
}
