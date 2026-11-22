using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// Which entities a policy applies to. This is the only place a policy names anything. Rules state conditions (see
/// <see cref="PolicyRule"/>). An empty scope governs every entity type, not none.
/// </summary>
public sealed class PolicyScope : ValueObject
{
    /// <summary>
    /// Governs everything at its policy's evaluation phase. A new instance per call, not a shared static: an owned
    /// type shared between owners corrupts both.
    /// </summary>
    public static PolicyScope Everything => new(null, null);

    private readonly List<string> _entityTypes = [];

    /// <summary>Kebab-case types this policy governs, e.g. "component", "environment".</summary>
    public IReadOnlyList<string> EntityTypes => _entityTypes.AsReadOnly();

    private readonly List<EntityRef> _specificEntities = [];
    public IReadOnlyList<EntityRef> SpecificEntities => _specificEntities.AsReadOnly();

    // EF Core
    private PolicyScope() { }

    public PolicyScope(IEnumerable<string>? entityTypes, IEnumerable<EntityRef>? specificEntities)
    {
        if (entityTypes is not null)
        {
            foreach (var type in entityTypes.Where(type => !string.IsNullOrWhiteSpace(type)))
            {
                var normalized = type.Trim().ToLowerInvariant();

                if (!_entityTypes.Contains(normalized))
                    _entityTypes.Add(normalized);
            }
        }

        if (specificEntities is not null)
        {
            foreach (var reference in specificEntities.Where(reference => reference is not null).Distinct())
                _specificEntities.Add(reference);
        }

        // A scope naming a specific entity of a type it does not govern would never match
        // anything — a contradiction worth catching where it is written.
        var contradictions = _specificEntities
            .Where(reference => _entityTypes.Count > 0 && !_entityTypes.Contains(reference.Type))
            .ToList();

        if (contradictions.Count > 0)
        {
            throw new OrchestratorDomainException(
                $"Scope names {contradictions[0]} but does not govern its type " +
                $"('{contradictions[0].Type}'), so it could never match.");
        }
    }

    public static PolicyScope ForTypes(params string[] entityTypes) => new(entityTypes, null);

    /// <summary>
    /// How narrowly this scope selects: 2 naming entities, 1 naming only types, 0 unrestricted. Where two policies
    /// set the same thing, the narrower one wins for what it names.
    /// </summary>
    public int Specificity => _specificEntities.Count > 0 ? 2 : _entityTypes.Count > 0 ? 1 : 0;

    public bool IsUnrestricted => _entityTypes.Count == 0 && _specificEntities.Count == 0;

    /// <summary>
    /// Naming specific entities narrows the scope to exactly those. Naming only types covers every entity of those
    /// types.
    /// </summary>
    public bool Covers(EntityRef candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (IsUnrestricted)
            return true;

        if (_specificEntities.Count > 0)
            return _specificEntities.Contains(candidate);

        return _entityTypes.Contains(candidate.Type);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        foreach (var type in _entityTypes.Order(StringComparer.Ordinal))
            yield return type;
        foreach (var reference in _specificEntities.OrderBy(reference => reference.ToString(), StringComparer.Ordinal))
            yield return reference;
    }
}
