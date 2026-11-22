namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// A value with one shape per type: an abstract record per concept, and a sealed record per value of its closed
/// <typeparamref name="TType"/>, each holding only the fields its type has (ADR003).
/// </summary>
public abstract record PolymorphicValueObject<TType>
    where TType : struct, Enum
{
    /// <summary>Which variant this is: what it is stored, read and served by.</summary>
    public abstract TType Type { get; }
}
