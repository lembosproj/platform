using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

internal static class EnvironmentInstanceHandlers
{
    internal const string EntityType = "EnvironmentInstance";

    internal static async ValueTask<SlotInstance> LoadAsync(
        IEnvironmentInstanceReader repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct)
    {
        var instance = await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);
        await ownership.EnsureReachesAsync(
            instance.OwnerId, instance.EnvironmentRef, name => $"{name}/{instance.SlotName}", ct);
        return instance;
    }

    /// <summary>
    /// Loads without an ownership check, for the observation path.
    /// </summary>
    /// <remarks>
    /// Recording what the execution plane found states what <em>is</em>. A reconciler makes that statement, not a
    /// person. A check on reach would make convergence depend on whichever principal happened to trigger the agent.
    /// The permission is the control here, not ownership.
    /// </remarks>
    internal static async ValueTask<SlotInstance> LoadForObservationAsync(
        IEnvironmentInstanceReader repository,
        Guid id,
        CancellationToken ct) =>
        await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);
}
