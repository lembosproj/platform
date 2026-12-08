using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

/// <remarks>A mutation that returns the instance re-reads it by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class EnvironmentInstanceMutations
{
    /// <summary>
    /// Stops new placements in a slot of an environment. What is deployed there keeps running and stays current. It
    /// builds nothing, so it publishes no version and starts no release.
    /// </summary>
    [Operation<CordonSlotCommand>]
    public static Task<SlotInstancePayload> CordonSlotAsync(
        CordonSlotCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CordonSlotCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, SlotInstancePayload.Of, SlotInstancePayload.Refused);

    /// <summary>Returns a cordoned or draining slot to schedulable.</summary>
    [Operation<UncordonSlotCommand>]
    public static Task<SlotInstancePayload> UncordonSlotAsync(
        UncordonSlotCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<UncordonSlotCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, SlotInstancePayload.Of, SlotInstancePayload.Refused);

    /// <summary>
    /// Empties a slot. A drain workflow waits for what is deployed there to leave and then, unless the slot is kept,
    /// tears it down. It moves nothing for the owners: <c>slotDrainPlan</c> shows what emptying it takes. When the slot
    /// is drained again while it waits, only the deadline moves. Returns the drain workflow.
    /// </summary>
    [Operation<DrainSlotCommand>]
    public static Task<WorkflowPayload> DrainSlotAsync(
        DrainSlotCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<DrainSlotCommand, Guid>(input, cancellationToken);
            return await mediator.SendAsync<GetDrainWorkflowQuery, WorkflowDto?>(new GetDrainWorkflowQuery(id), cancellationToken);
        }, WorkflowPayload.Of, WorkflowPayload.Refused);

    [Operation<RecordEnvironmentInstanceObservedStateCommand>]
    public static Task<SlotInstancePayload> RecordEnvironmentInstanceObservedStateAsync(
        RecordEnvironmentInstanceObservedStateCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordEnvironmentInstanceObservedStateCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SlotInstancePayload.Of, SlotInstancePayload.Refused);

    [Operation<RecordEnvironmentInstanceHealthCommand>]
    public static Task<SlotInstancePayload> RecordEnvironmentInstanceHealthAsync(
        RecordEnvironmentInstanceHealthCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordEnvironmentInstanceHealthCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SlotInstancePayload.Of, SlotInstancePayload.Refused);

    /// <summary>Brings a torn-down slot back, built from the version in force.</summary>
    [Operation<RecreateEnvironmentInstanceCommand>]
    public static Task<SlotInstancePayload> RecreateEnvironmentInstanceAsync(
        RecreateEnvironmentInstanceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecreateEnvironmentInstanceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, SlotInstancePayload.Of, SlotInstancePayload.Refused);

    private static async Task<SlotInstanceModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentInstanceByIdQuery, SlotInstanceModel?>(
            new GetEnvironmentInstanceByIdQuery(id), cancellationToken);
}

public sealed record SlotInstancePayload(SlotInstanceModel? SlotInstance, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static SlotInstancePayload Of(SlotInstanceModel? slotInstance) => new(slotInstance, []);

    internal static SlotInstancePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
