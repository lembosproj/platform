using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.States;

/// <summary>
/// The state the platform keeps: which version is which, and who holds it. Never the state's content.
/// </summary>
[QueryType]
public static partial class StateQueries
{
    /// <summary>
    /// The state kept at one address (a group's <c>stateAddress</c>), or null when none is kept there.
    /// </summary>
    [Operation<GetStateFileQuery>]
    public static async Task<StateFileModel?> GetStateFileAsync(
        string address,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetStateFileQuery, StateFileModel?>(new GetStateFileQuery(address), cancellationToken);

    /// <summary>
    /// Every state kept for one slot of an environment: the slot's level and the workloads placed there.
    /// </summary>
    [Operation<ListSlotStateFilesQuery>]
    public static async Task<IReadOnlyList<StateFileModel>> GetSlotStateFilesAsync(
        Guid environmentId,
        string slotName,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListSlotStateFilesQuery, IReadOnlyList<StateFileModel>>(
            new ListSlotStateFilesQuery(environmentId, slotName), cancellationToken);

    /// <summary>
    /// The state kept for an environment's foundation, which every slot shares. Null when none is kept.
    /// </summary>
    [Operation<GetFoundationStateFileQuery>]
    public static async Task<StateFileModel?> GetFoundationStateFileAsync(
        Guid environmentId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetFoundationStateFileQuery, StateFileModel?>(
            new GetFoundationStateFileQuery(environmentId), cancellationToken);
}

[ObjectType<StateLockModel>]
public static partial class StateLockNode
{
    /// <summary>
    /// The work holding the lock, as a list shows it, so a page can name and open it rather than show an id. Null when
    /// that work is gone. That is the lock somebody releases by hand.
    /// </summary>
    [FieldPermission(PermissionNames.AutomationWorkflowsRead)]
    public static async Task<GroupExecutionSummaryDto?> GetHolderAsync(
        [Parent] StateLockModel held,
        IGroupExecutionSummaryByIdDataLoader groupExecutionSummaryById,
        CancellationToken cancellationToken) =>
        await groupExecutionSummaryById.LoadAsync(held.HolderId, cancellationToken);
}
