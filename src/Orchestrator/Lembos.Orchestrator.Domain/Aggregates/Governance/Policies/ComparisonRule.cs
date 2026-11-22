using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>How a fact compares to one value: equal, not equal, or — for a number — above or below it.</summary>
public sealed record ComparisonRule : PolicyRule
{
    public ComparisonRule(PolicyFact fact, PolicyComparison comparison, string value, string? message = null)
        : base(fact, message)
    {
        if (!Enum.IsDefined(comparison))
            throw new OrchestratorDomainException($"Invalid comparison '{comparison}'.");
        if (string.IsNullOrWhiteSpace(value))
            throw new OrchestratorDomainException($"Rule value is required for operator '{comparison}'.");

        Comparison = comparison;
        EnsureSupported();
        Value = Canonical(fact, value);
    }

    public PolicyComparison Comparison { get; }

    /// <summary>The value compared to, in the spelling the fact is supplied with.</summary>
    public string Value { get; }

    public override PolicyRuleType Type => PolicyRuleType.Comparison;

    public override PolicyRuleOperator Operator => Comparison switch
    {
        PolicyComparison.Equals => PolicyRuleOperator.Equals,
        PolicyComparison.NotEquals => PolicyRuleOperator.NotEquals,
        PolicyComparison.GreaterThan => PolicyRuleOperator.GreaterThan,
        PolicyComparison.GreaterThanOrEqual => PolicyRuleOperator.GreaterThanOrEqual,
        PolicyComparison.LessThan => PolicyRuleOperator.LessThan,
        _ => PolicyRuleOperator.LessThanOrEqual
    };

    /// <summary>Compares as the fact's declared <see cref="PolicyFact.ValueType"/>, not as strings.</summary>
    public override PolicyRuleOutcome Evaluate(PolicyFacts facts)
    {
        if (Supplied(facts) is not { } values)
            return PolicyRuleOutcome.Indeterminate;

        return Comparison == PolicyComparison.NotEquals
            ? Negate(AnyOf(values, actual => Satisfied(CompareTo(actual) == 0)))
            : AnyOf(values, OutcomeFor);
    }

    private PolicyRuleOutcome OutcomeFor(string actual) => Comparison switch
    {
        PolicyComparison.Equals => Satisfied(CompareTo(actual) == 0),
        PolicyComparison.GreaterThan => Ordered(actual, comparison => comparison > 0),
        PolicyComparison.GreaterThanOrEqual => Ordered(actual, comparison => comparison >= 0),
        PolicyComparison.LessThan => Ordered(actual, comparison => comparison < 0),
        PolicyComparison.LessThanOrEqual => Ordered(actual, comparison => comparison <= 0),
        _ => PolicyRuleOutcome.Indeterminate
    };

    /// <summary>A value that is not a number cannot be ordered, so the rule is Indeterminate, not failed.</summary>
    private PolicyRuleOutcome Ordered(string actual, Func<int, bool> accept)
    {
        if (!TryParseNumber(actual, out var actualNumber) || !TryParseNumber(Value, out var expectedNumber))
            return PolicyRuleOutcome.Indeterminate;

        return Satisfied(accept(actualNumber.CompareTo(expectedNumber)));
    }

    private int CompareTo(string actual) => Fact.ValueType switch
    {
        PolicyFactValueType.Number when TryParseNumber(actual, out var left) && TryParseNumber(Value, out var right) =>
            left.CompareTo(right),
        // Booleans and text compare case-insensitively: a fact written "True" and a rule written "true" mean the same
        // thing, and treating them as different would fail a rule that is actually met.
        _ => string.Compare(actual, Value, StringComparison.OrdinalIgnoreCase)
    };

    private static bool TryParseNumber(string value, out decimal number) =>
        decimal.TryParse(
            value,
            System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture,
            out number);

    private protected override string Describe() => $"{Fact.Field} {Operator} {Value}";
}
