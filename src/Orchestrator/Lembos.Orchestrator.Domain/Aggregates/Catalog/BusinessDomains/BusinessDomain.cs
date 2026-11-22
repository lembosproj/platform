using Lembos.Core;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;

/// <summary>
/// A grouping of software systems that represents an area of the business. It can nest under a broader business
/// domain. A parent must be strictly broader than its child, by <see cref="Type"/>.
/// </summary>
public class BusinessDomain : CatalogEntity, IArchivable
{
    public override string EntityType => CatalogEntityTypes.BusinessDomain;

    public BusinessDomainType Type { get; private set; }

    public Guid? ParentBusinessDomainId { get; private set; }
    public virtual BusinessDomain? ParentBusinessDomain { get; private set; }
    public BusinessDomainStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == BusinessDomainStatus.Archived;

    // EF Core
    protected BusinessDomain() { }

    public BusinessDomain(
        QualifiedName name,
        Guid ownerId,
        BusinessDomainType type,
        Guid? parentBusinessDomainId,
        BusinessDomainType? parentType,
        CatalogMetadata? metadata,
        Guid? createdById)
        : base(name, ownerId, metadata, createdById)
    {
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid business domain type '{type}'.");
        if (parentBusinessDomainId == Id)
            throw new OrchestratorDomainException("A business domain cannot be its own parent.");

        EnsureParentIsBroader(type, parentBusinessDomainId, parentType);

        Type = type;
        ParentBusinessDomainId = parentBusinessDomainId;
        Status = BusinessDomainStatus.Active;

        RaiseDomainEvent(new BusinessDomainCreatedDomainEvent(Id, name.ToString(), type.ToString()));
    }

    // ── Mutations ──

    /// <summary>
    /// Moves this domain up or down the ladder. The caller passes <paramref name="parentType"/> and
    /// <paramref name="hasChildDomains"/>, because a domain cannot see its parent or its children.
    /// </summary>
    public void ChangeType(
        BusinessDomainType newType,
        BusinessDomainType? parentType,
        bool hasChildDomains,
        Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (!Enum.IsDefined(newType))
            throw new OrchestratorDomainException($"Invalid business domain type '{newType}'.");
        if (Type == newType)
            return;

        EnsureParentIsBroader(newType, ParentBusinessDomainId, parentType);

        if (hasChildDomains && !CanParent(newType))
            throw new OrchestratorDomainException(
                $"Business domain '{Name}' cannot become {Article.Before(newType)}: it has child domains, and a "
                + $"{newType} cannot parent a domain.");

        var oldType = Type;
        Type = newType;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new BusinessDomainTypeChangedDomainEvent(Id, oldType.ToString(), newType.ToString()));
    }

    /// <summary>
    /// <paramref name="newParentAncestorIds"/> is the full ancestor chain of
    /// <paramref name="newParentBusinessDomainId"/>, including itself, and <paramref name="newParentType"/> is its
    /// type. The caller reads both, because one instance cannot see the rest of the hierarchy.
    /// </summary>
    public void ChangeParent(
        Guid? newParentBusinessDomainId,
        BusinessDomainType? newParentType,
        IReadOnlyCollection<Guid> newParentAncestorIds,
        Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (newParentBusinessDomainId is not null && newParentAncestorIds.Contains(Id))
            throw new OrchestratorDomainException(
                $"Cannot set parent business domain '{newParentBusinessDomainId}': would create a cyclic business domain hierarchy.");

        EnsureParentIsBroader(Type, newParentBusinessDomainId, newParentType);

        if (ParentBusinessDomainId == newParentBusinessDomainId)
            return;

        var oldParentBusinessDomainId = ParentBusinessDomainId;
        ParentBusinessDomainId = newParentBusinessDomainId;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new BusinessDomainParentChangedDomainEvent(Id, oldParentBusinessDomainId, newParentBusinessDomainId));
    }

    public void Archive(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status == BusinessDomainStatus.Archived)
            throw new OrchestratorDomainException($"Business domain '{Name}' is already archived.");

        Status = BusinessDomainStatus.Archived;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityArchivedDomainEvent(Id, EntityType));
    }

    public void Restore(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status != BusinessDomainStatus.Archived)
            throw new OrchestratorDomainException($"Business domain '{Name}' is not archived.");

        Status = BusinessDomainStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityRestoredDomainEvent(Id, EntityType));
    }

    /// <summary>Whether a domain of this type may parent another domain at all.</summary>
    public static bool CanParent(BusinessDomainType type) => type != BusinessDomainType.Capability;

    private void EnsureParentIsBroader(
        BusinessDomainType type,
        Guid? parentId,
        BusinessDomainType? parentType)
    {
        if (parentId is null)
            return;
        if (parentType is null)
            throw new OrchestratorDomainException(
                $"Parent business domain '{parentId}' was supplied without its type, so the nesting "
                + "rules cannot be checked.");
        if (!CanParent(parentType.Value))
            throw new OrchestratorDomainException(
                $"Business domain '{parentId}' is {Article.Before(parentType)} and cannot parent a domain.");
        if ((int)parentType.Value >= (int)type)
            throw new OrchestratorDomainException(
                $"{Article.CapitalBefore(type)} cannot nest under {Article.Before(parentType)}: a parent business domain must be "
                + "strictly broader than its child.");
    }
}
