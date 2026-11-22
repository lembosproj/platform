using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery;

/// <summary>
/// The instance of a dependency that a consumer in one slot reads. This is its placement in the consumer's own slot,
/// else its one placement in the environment. When the dependency is placed in several other slots, no one instance
/// can be chosen.
/// </summary>
/// <param name="Instance">
/// The placement the consumer reads. Null when there is none, or when no one placement can be chosen.
/// </param>
/// <param name="OtherSlots">
/// The slots the dependency is placed in when none of them is the consumer's, so the binding is ambiguous.
/// </param>
internal sealed record DependencyBinding(WorkloadInstance? Instance, IReadOnlyList<string> OtherSlots)
{
    /// <summary>
    /// True when the dependency is placed in several slots of the environment and not in the consumer's. No one of them
    /// can be chosen to read.
    /// </summary>
    public bool IsAmbiguous => Instance is null && OtherSlots.Count > 1;
}

/// <summary>
/// Works out which instance of a dependency a consumer reads. The code that reads its outputs and the code that waits
/// for them to be built both use it, so the two never disagree (ADR014).
/// </summary>
/// <remarks>
/// <b>The interim binding rule.</b> When the dependency is placed in the consumer's own slot, the consumer reads it
/// there, so each of the consumer's slots has its own instance. Otherwise the consumer reads it in the one slot of the
/// environment that it is placed in, and every slot of the consumer shares that instance. When the dependency is placed
/// in several slots and not in this one, the binding is ambiguous and nothing is read. The consumer is never pointed at
/// another market's data. A torn-down placement does not count as placed. Declared binding modes are deferred.
/// </remarks>
internal static class DependencyBindingResolver
{
    internal static async ValueTask<DependencyBinding> ForAsync(
        EntityRef dependency,
        Guid environmentId,
        string slotName,
        IWorkloadInstanceReader workloadInstances,
        CancellationToken ct)
    {
        var placed = (await workloadInstances.GetBySubjectAsync(dependency, ct))
            .Where(instance => instance.EnvironmentRef.Id == environmentId && instance.Lifecycle != InstanceLifecycle.Terminated)
            .ToList();

        if (placed.FirstOrDefault(instance => instance.SlotName == slotName) is { } own)
            return new DependencyBinding(own, []);

        var slots = placed.Select(instance => instance.SlotName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        return slots.Count == 1 ? new DependencyBinding(placed[0], []) : new DependencyBinding(null, slots);
    }
}
