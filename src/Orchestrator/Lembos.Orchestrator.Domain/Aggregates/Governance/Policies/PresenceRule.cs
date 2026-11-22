namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>That a fact is given and not empty, or that it is not — the one rule a fact not supplied decides.</summary>
public sealed record PresenceRule : PolicyRule
{
    /// <param name="present">True where the fact must be given; false where it must be absent or empty.</param>
    public PresenceRule(PolicyFact fact, bool present, string? message = null)
        : base(fact, message)
    {
        Present = present;
        EnsureSupported();
    }

    public bool Present { get; }

    public override PolicyRuleType Type => PolicyRuleType.Presence;

    public override PolicyRuleOperator Operator => Present ? PolicyRuleOperator.Exists : PolicyRuleOperator.NotExists;

    public override PolicyRuleOutcome Evaluate(PolicyFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var given = facts.TryGetAll(Fact, out var values) && values.Any(value => !string.IsNullOrEmpty(value));
        return Satisfied(given == Present);
    }

    private protected override string Describe() => $"{Fact.Field} {Operator}";
}
