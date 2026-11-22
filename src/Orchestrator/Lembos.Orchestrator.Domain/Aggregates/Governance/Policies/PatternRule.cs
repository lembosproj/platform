using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>Whether a text fact matches a pattern, where <c>*</c> stands for any run of characters.</summary>
public sealed record PatternRule : PolicyRule
{
    public PatternRule(PolicyFact fact, string pattern, string? message = null)
        : base(fact, message)
    {
        EnsureSupported();

        if (string.IsNullOrWhiteSpace(pattern))
            throw new OrchestratorDomainException($"A pattern is required for a rule on '{fact.Field}'.");

        Pattern = pattern.Trim();
        EnsureNoPrincipalReference(fact, Pattern);
    }

    /// <summary>
    /// What the fact must match. Not a value of the fact, so it is held to what it can match rather than to the fact's
    /// set of values.
    /// </summary>
    public string Pattern { get; }

    public override PolicyRuleType Type => PolicyRuleType.Pattern;

    public override PolicyRuleOperator Operator => PolicyRuleOperator.Matches;

    public override PolicyRuleOutcome Evaluate(PolicyFacts facts)
    {
        if (Supplied(facts) is not { } values)
            return PolicyRuleOutcome.Indeterminate;

        return AnyOf(values, actual => Satisfied(Matches(actual)));
    }

    private bool Matches(string actual)
    {
        var pattern = "^" + string.Join(
            ".*",
            Pattern.Split('*').Select(System.Text.RegularExpressions.Regex.Escape)) + "$";

        return System.Text.RegularExpressions.Regex.IsMatch(
            actual,
            pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
    }

    private protected override string Describe() => $"{Fact.Field} {Operator} {Pattern}";
}
