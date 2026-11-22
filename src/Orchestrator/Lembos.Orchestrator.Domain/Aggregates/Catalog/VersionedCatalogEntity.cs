using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

/// <summary>
/// The base for a Catalog type with versioned content, today only Api. A class has one base, so this repeats the thin
/// delegation in <see cref="CatalogEntity"/> on top of <see cref="PublishableEntity{TCreator,TOwner,TVersion}"/>.
/// </summary>
public abstract class VersionedCatalogEntity<TVersion>
    : PublishableEntity<Principal, Group, TVersion>, IAggregateRoot, ICatalogEntity
    where TVersion : VersionEntity
{
    public QualifiedName Name { get; private set; } = null!;
    public CatalogMetadata Metadata { get; private set; } = CatalogMetadata.Empty;

    public abstract string EntityType { get; }

    public EntityRef ToRef() => EntityRef.To(EntityType, Id);

    // Required by EF Core
    protected VersionedCatalogEntity() { }

    protected VersionedCatalogEntity(
        QualifiedName name,
        Guid ownerId,
        CatalogMetadata? metadata,
        Guid? createdById)
        : base(ownerId, createdById)
    {
        Name = name ?? throw new OrchestratorDomainException("Name is required.");
        Metadata = metadata ?? CatalogMetadata.Empty;
    }

    // ── Shared mutation methods (mirror CatalogEntity) ──

    public void Rename(QualifiedName newName, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (newName is null)
            throw new OrchestratorDomainException("Name is required.");
        if (Name == newName)
            return;

        var oldName = Name;
        Name = newName;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new CatalogEntityRenamedDomainEvent(
            Id, EntityType, oldName.ToString(), newName.ToString()));
    }

    public void UpdateDescription(string? description, Guid modifiedByUserId) =>
        ApplyMetadata(Metadata.WithDescription(description), modifiedByUserId);

    public void ReplaceTags(IEnumerable<string> tags, Guid modifiedByUserId) =>
        ApplyMetadata(Metadata.WithTags(tags), modifiedByUserId);

    public void ReplaceLinks(IEnumerable<EntityLink> links, Guid modifiedByUserId) =>
        ApplyMetadata(Metadata.WithLinks(links), modifiedByUserId);

    protected override void OnOwnerChanged(Guid oldOwnerId, Guid newOwnerId) =>
        RaiseDomainEvent(new CatalogEntityOwnerChangedDomainEvent(Id, EntityType, oldOwnerId, newOwnerId));

    protected override string DescribeSelf() => Name.ToString();

    private void ApplyMetadata(CatalogMetadata next, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Metadata == next)
            return;

        var previous = Metadata;
        Metadata = next;
        Touch(modifiedByUserId);

        foreach (var raised in CatalogMetadataDiff.Between(Id, EntityType, previous, next))
            RaiseDomainEvent(raised);
    }

    protected static void RequireActor(Guid modifiedByUserId)
    {
        if (modifiedByUserId == Guid.Empty)
            throw new OrchestratorDomainException("Modifying user is required.");
    }
}
