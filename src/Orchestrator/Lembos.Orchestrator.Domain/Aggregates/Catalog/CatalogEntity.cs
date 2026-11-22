using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

/// <summary>
/// The base for the Catalog types without versioned content. Each type declares its own status enum and its own
/// Archive and Restore, so one type's values can change without the others.
/// </summary>
public abstract class CatalogEntity : OwnedEntity<Principal, Group>, IAggregateRoot, ICatalogEntity
{
    public QualifiedName Name { get; private set; } = null!;
    public CatalogMetadata Metadata { get; private set; } = CatalogMetadata.Empty;

    /// <summary>The kebab-case type, one of <see cref="CatalogEntityTypes"/>.</summary>
    public abstract string EntityType { get; }

    public EntityRef ToRef() => EntityRef.To(EntityType, Id);

    // Required by EF Core
    protected CatalogEntity() { }

    protected CatalogEntity(
        QualifiedName name,
        Guid ownerId,
        CatalogMetadata? metadata,
        Guid? createdById)
        : base(ownerId, createdById)
    {
        Name = name ?? throw new OrchestratorDomainException("Name is required.");
        Metadata = metadata ?? CatalogMetadata.Empty;
    }

    // ── Shared mutation methods ──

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
