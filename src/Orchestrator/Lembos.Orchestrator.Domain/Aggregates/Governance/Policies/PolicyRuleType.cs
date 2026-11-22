namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>What a <see cref="PolicyRule"/> tests of its fact, which decides the fields it has.</summary>
public enum PolicyRuleType
{
    /// <summary>That the fact is given, or that it is not (<see cref="PresenceRule"/>).</summary>
    Presence = 1,

    /// <summary>How the fact compares to one value (<see cref="ComparisonRule"/>).</summary>
    Comparison = 2,

    /// <summary>Whether the fact is one of a set of values (<see cref="MembershipRule"/>).</summary>
    Membership = 3,

    /// <summary>Whether the fact matches a pattern (<see cref="PatternRule"/>).</summary>
    Pattern = 4
}
