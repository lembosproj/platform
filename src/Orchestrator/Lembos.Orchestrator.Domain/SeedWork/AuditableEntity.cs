namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// Base class for entities that track creation and modification audit data, plus optimistic concurrency.
/// <typeparamref name="TCreator"/> is the entity type that represents the actor (typically <c>User</c>).
/// </summary>
public abstract class AuditableEntity<TCreator> : Entity, IAuditableEntity
    where TCreator : Entity
{
    public DateTimeOffset CreatedAt { get; protected set; }
    public Guid? CreatedById { get; protected set; }
    public virtual TCreator? CreatedBy { get; protected set; }
    public DateTimeOffset? LastModifiedAt { get; protected set; }
    public Guid? LastModifiedById { get; protected set; }
    public virtual TCreator? LastModifiedBy { get; protected set; }

    /// <summary>Incremented on each mutation. Maps to EF Core's concurrency token.</summary>
    public long ConcurrencyToken { get; protected set; }

    // EF Core
    protected AuditableEntity() { }

    protected AuditableEntity(Guid? createdById)
    {
        Id = Guid.CreateVersion7();
        CreatedAt = DateTimeOffset.UtcNow;
        CreatedById = createdById;
        ConcurrencyToken = 1;
    }

    protected void Touch(Guid? modifiedByUserId)
    {
        LastModifiedAt = DateTimeOffset.UtcNow;
        LastModifiedById = modifiedByUserId;
        ConcurrencyToken++;
    }
}
