using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>A component placed in one slot of one environment, and the build it runs there.</summary>
/// <remarks>
/// It may have no build yet: a placement can exist before any release has chosen what runs there (ADR005), and the
/// rollout that does records its build on it.
/// </remarks>
public sealed class ComponentInstance : WorkloadInstance
{
    // EF Core
    private ComponentInstance() { }

    public ComponentInstance(
        EntityRef subjectRef,
        EntityRef environmentRef,
        Guid environmentInstanceId,
        string slotName,
        DesiredState desired,
        Guid ownerId,
        Guid? createdById)
        : base(InstanceType.Component, CatalogEntityTypes.Component, subjectRef, environmentRef, environmentInstanceId,
            slotName, desired, ownerId, createdById)
    {
    }
}
