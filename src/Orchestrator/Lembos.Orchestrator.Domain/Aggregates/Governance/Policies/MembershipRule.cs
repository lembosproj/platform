using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>Whether a fact is one of a set of values, or none of them.</summary>
public sealed record MembershipRule : PolicyRule
{
    /// <param name="values">
    /// The set. Each value is checked against the fact's values and kept in the spelling the fact is supplied with.
    /// </param>
    /// <param name="excluded">True where the fact must be none of the values.</param>
    public MembershipRule(PolicyFact fact, IReadOnlyList<string> values, bool excluded, string? message = null)
        : base(fact, message)
    {
        ArgumentNullException.ThrowIfNull(values);

        Excluded = excluded;
        EnsureSupported();

        Values =
        [
            .. values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => Canonical(fact, value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
        ];

        if (Values.Count == 0)
            throw new OrchestratorDomainException($"A rule asking whether '{fact.Field}' is one of a set names at least one value.");
    }

    public IReadOnlyList<string> Values { get; }

    public bool Excluded { get; }

    public override PolicyRuleType Type => PolicyRuleType.Membership;

    public override PolicyRuleOperator Operator => Excluded ? PolicyRuleOperator.NotIn : PolicyRuleOperator.In;

    public override PolicyRuleOutcome Evaluate(PolicyFacts facts)
    {
        if (Supplied(facts) is not { } values)
            return PolicyRuleOutcome.Indeterminate;

        var outcome = AnyOf(values, actual => Satisfied(Contains(actual)));
        return Excluded ? Negate(outcome) : outcome;
    }

    private bool Contains(string actual) =>
        Values.Any(element => string.Equals(element, actual, StringComparison.OrdinalIgnoreCase));

    /// <summary>By the set's members in order, since a list compares by reference.</summary>
    public bool Equals(MembershipRule? other) =>
        other is not null
        && Fact == other.Fact
        && Message == other.Message
        && Excluded == other.Excluded
        && Values.SequenceEqual(other.Values, StringComparer.Ordinal);

    public override int GetHashCode() =>
        Values.Aggregate(HashCode.Combine(Fact, Excluded), (hash, value) => HashCode.Combine(hash, value));

    private protected override string Describe() => $"{Fact.Field} {Operator} {string.Join(',', Values)}";
}
