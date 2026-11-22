using System.Runtime.CompilerServices;

namespace Lembos.Orchestrator.Domain.SeedWork;

public abstract class Entity : IEquatable<Entity>
{
    private readonly int _requestedHashCode;

    public Guid Id
    {
        get;
        protected init
        {
            field = value;
            _requestedHashCode = value.GetHashCode() ^ 31;
        }
    }

    private List<IDomainEvent>? _domainEvents;

    public IReadOnlyCollection<IDomainEvent>? DomainEvents => _domainEvents?.AsReadOnly();

    protected void RaiseDomainEvent(IDomainEvent eventItem)
    {
        _domainEvents ??= [];
        _domainEvents.Add(eventItem);
    }

    public void RemoveDomainEvent(IDomainEvent eventItem)
    {
        _domainEvents?.Remove(eventItem);
    }

    public void ClearDomainEvents()
    {
        _domainEvents?.Clear();
    }

    private bool IsTransient() => Id == Guid.Empty;

    public override bool Equals(object? obj)
    {
        if (obj is not Entity item)
            return false;

        if (ReferenceEquals(this, obj))
            return true;

        if (GetType() != obj.GetType())
            return false;

        if (item.IsTransient() || IsTransient())
            return false;

        return item.Id == Id;
    }

    public bool Equals(Entity? other) => Equals((object?)other);

    public override int GetHashCode() => IsTransient() ? RuntimeHelpers.GetHashCode(this) : _requestedHashCode;

    public static bool operator ==(Entity? left, Entity? right)
    {
        return left?.Equals(right) ?? Equals(right, null);
    }

    public static bool operator !=(Entity? left, Entity? right) => !(left == right);
}
