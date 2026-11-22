using Lembos.Core.Catalog;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;

/// <summary>
/// A group of Components, Apis and Resources that together form a capability. It may belong to a business domain. It
/// has no type of its own, because no blueprint would give a type meaning here.
/// </summary>
public class SoftwareSystem : CatalogEntity, IArchivable
{
    public override string EntityType => CatalogEntityTypes.SoftwareSystem;

    public Guid? BusinessDomainId { get; private set; }
    public virtual BusinessDomains.BusinessDomain? BusinessDomain { get; private set; }
    public SoftwareSystemStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == SoftwareSystemStatus.Archived;

    // EF Core
    protected SoftwareSystem() { }

    public SoftwareSystem(
        QualifiedName name,
        Guid ownerId,
        Guid? businessDomainId,
        CatalogMetadata? metadata,
        Guid? createdById)
        : base(name, ownerId, metadata, createdById)
    {
        BusinessDomainId = businessDomainId;
        Status = SoftwareSystemStatus.Active;

        RaiseDomainEvent(new SoftwareSystemCreatedDomainEvent(Id, name.ToString(), businessDomainId));
    }

    // ── Mutations ──

    public void ChangeBusinessDomain(Guid? newBusinessDomainId, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (BusinessDomainId == newBusinessDomainId)
            return;

        var oldBusinessDomainId = BusinessDomainId;
        BusinessDomainId = newBusinessDomainId;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new SoftwareSystemBusinessDomainChangedDomainEvent(Id, oldBusinessDomainId, newBusinessDomainId));
    }

    public void Archive(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status == SoftwareSystemStatus.Archived)
            throw new OrchestratorDomainException($"SoftwareSystem '{Name}' is already archived.");

        Status = SoftwareSystemStatus.Archived;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityArchivedDomainEvent(Id, EntityType));
    }

    public void Restore(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status != SoftwareSystemStatus.Archived)
            throw new OrchestratorDomainException($"SoftwareSystem '{Name}' is not archived.");

        Status = SoftwareSystemStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityRestoredDomainEvent(Id, EntityType));
    }
}
