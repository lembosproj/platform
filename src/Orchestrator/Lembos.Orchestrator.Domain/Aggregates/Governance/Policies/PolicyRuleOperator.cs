namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// How a <see cref="PolicyRule"/> reads: the words an author picks a rule by, and what
/// <see cref="PolicyFact.Supports"/> is asked. Each rule type works out its own operator from its fields; none is
/// stored.
/// </summary>
public enum PolicyRuleOperator
{
    /// <summary>A <see cref="ComparisonRule"/>: the fact is the value.</summary>
    Equals = 1,

    /// <summary>A <see cref="ComparisonRule"/>: the fact is not the value.</summary>
    NotEquals = 2,

    /// <summary>A <see cref="MembershipRule"/>: the fact is one of the values.</summary>
    In = 3,

    /// <summary>A <see cref="MembershipRule"/>, excluded: the fact is none of the values.</summary>
    NotIn = 4,

    /// <summary>The ordering <see cref="ComparisonRule"/>s, for number facts only.</summary>
    GreaterThan = 5,
    GreaterThanOrEqual = 6,
    LessThan = 7,
    LessThanOrEqual = 8,

    /// <summary>A <see cref="PatternRule"/>, for text facts only.</summary>
    Matches = 9,

    /// <summary>A <see cref="PresenceRule"/>: the fact is given and not empty.</summary>
    Exists = 10,

    /// <summary>A <see cref="PresenceRule"/>, not present: the fact is absent or empty.</summary>
    NotExists = 11
}
