using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.SeedWork;

/// <summary>
/// A typed pointer to an aggregate in another Bounded Context: the kebab-case type plus the id (ADR004).
/// </summary>
/// <remarks>
/// <see cref="Type"/> is checked for shape only, never against a closed set. It uses the same kebab-case vocabulary as
/// <see cref="IDomainEvent.EntityType"/>, so the two agree by convention.
/// </remarks>
public sealed class EntityRef : ValueObject
{
    public string Type { get; private set; } = null!;
    public Guid Id { get; private set; }

    // EF Core
    private EntityRef() { }

    public EntityRef(string type, Guid id)
    {
        if (string.IsNullOrWhiteSpace(type))
            throw new OrchestratorDomainException("Entity reference type is required.");
        if (!IsKebabCase(type))
            throw new OrchestratorDomainException(
                $"Entity reference type '{type}' must be kebab-case (lowercase letters, digits, and hyphens).");
        if (id == Guid.Empty)
            throw new OrchestratorDomainException("Entity reference id is required.");

        Type = type;
        Id = id;
    }

    public static EntityRef To(string type, Guid id) => new(type, id);

    /// <summary>Renders as <c>type:id</c>, e.g. <c>component:0198c0de-…</c>.</summary>
    public override string ToString() => $"{Type}:{Id}";

    /// <summary>
    /// Reads a reference back from its <see cref="ToString"/> form, as found in a claim, a request body or a policy
    /// rule value.
    /// </summary>
    public static bool TryParse(string? value, out EntityRef result)
    {
        result = null!;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        var separator = value.IndexOf(':');
        if (separator <= 0 || separator == value.Length - 1)
            return false;

        var type = value[..separator];
        if (!IsKebabCase(type))
            return false;

        if (!Guid.TryParse(value[(separator + 1)..], out var id) || id == Guid.Empty)
            return false;

        result = new EntityRef(type, id);
        return true;
    }

    public static EntityRef Parse(string value) =>
        TryParse(value, out var result)
            ? result
            : throw new OrchestratorDomainException($"'{value}' is not a valid entity reference.");

    private static bool IsKebabCase(string value)
    {
        if (value[0] == '-' || value[^1] == '-')
            return false;

        return value.Select(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
            .All(isAllowed => isAllowed);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Type;
        yield return Id;
    }
}
