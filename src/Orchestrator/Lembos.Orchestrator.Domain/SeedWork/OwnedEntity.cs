using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// Base class for auditable entities that are owned by another entity, typically a <c>Group</c>. It holds the
/// <see cref="ChangeOwner"/> rule that every owned aggregate shares.
/// </summary>
public abstract class OwnedEntity<TCreator, TOwner> : AuditableEntity<TCreator>, IOwnedEntity<TOwner>
    where TCreator : Entity
    where TOwner : Entity
{
    public Guid OwnerId { get; protected set; }
    public virtual TOwner? Owner { get; protected set; }

    // EF Core
    protected OwnedEntity() { }

    protected OwnedEntity(Guid ownerId, Guid? createdById)
        : base(createdById)
    {
        if (ownerId == Guid.Empty)
            throw new OrchestratorDomainException("Owner is required.");

        OwnerId = ownerId;
    }

    public void ChangeOwner(Guid newOwnerId, Guid? modifiedByUserId)
    {
        if (newOwnerId == Guid.Empty)
            throw new OrchestratorDomainException("Owner cannot be empty.");

        var oldOwnerId = OwnerId;
        OwnerId = newOwnerId;
        Touch(modifiedByUserId);
        OnOwnerChanged(oldOwnerId, newOwnerId);
    }

    protected virtual void OnOwnerChanged(Guid oldOwnerId, Guid newOwnerId) { }
}
