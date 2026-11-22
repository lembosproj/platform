using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>A resource placed in one slot of one environment, provisioned from its blueprint version.</summary>
public sealed class ResourceInstance : WorkloadInstance
{
    // EF Core
    private ResourceInstance() { }

    public ResourceInstance(
        EntityRef subjectRef,
        EntityRef environmentRef,
        Guid environmentInstanceId,
        string slotName,
        DesiredState desired,
        Guid ownerId,
        Guid? createdById)
        : base(InstanceType.Resource, CatalogEntityTypes.Resource, subjectRef, environmentRef, environmentInstanceId,
            slotName, desired, ownerId, createdById)
    {
    }

    /// <summary>
    /// A resource must not pin an artifact. A database is provisioned from a blueprint, and nothing downstream could
    /// make sense of an artifact on one.
    /// </summary>
    protected override void ValidateDesired(DesiredState desired)
    {
        if (desired.ArtifactRef is not null)
        {
            throw new OrchestratorDomainException(
                "A resource instance cannot pin an artifact. Resources are provisioned from a blueprint, not built from source.");
        }
    }
}
