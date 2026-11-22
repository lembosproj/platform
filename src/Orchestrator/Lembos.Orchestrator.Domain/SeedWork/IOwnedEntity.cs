namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>An entity with a typed owner, typically a <c>Group</c>.</summary>
public interface IOwnedEntity<out TOwner> where TOwner : Entity
{
    Guid OwnerId { get; }
    TOwner? Owner { get; }
}
