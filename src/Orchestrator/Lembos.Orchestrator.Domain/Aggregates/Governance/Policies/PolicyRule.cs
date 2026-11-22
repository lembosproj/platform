using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// One condition within a <see cref="PolicyVersion"/> on a known <see cref="PolicyFact"/>, a type per
/// <see cref="PolicyRuleType"/>: that the fact is given (<see cref="PresenceRule"/>), that it compares to a value
/// (<see cref="ComparisonRule"/>), that it is one of a set (<see cref="MembershipRule"/>), or that it matches a pattern
/// (<see cref="PatternRule"/>). Each holds only what its test needs.
/// </summary>
/// <remarks>
/// A rule states a condition on facts, never an identity. Every type rejects a value that names an entity, so
/// Governance never becomes an access-control store (ADR006). Naming entities is <see cref="PolicyScope"/>'s job.
/// </remarks>
public abstract record PolicyRule : PolymorphicValueObject<PolicyRuleType>
{
    /// <summary>Types that identify a principal rather than a resource.</summary>
    private static readonly string[] PrincipalTypes = ["user", "group", "role", "service-account"];

    public PolicyFact Fact { get; }

    /// <summary>Shown to the developer whose request the rule blocked.</summary>
    public string? Message { get; }

    /// <summary>
    /// How the rule reads ("is", "is one of", "is given"), worked out from its type's own fields.
    /// <see cref="PolicyFact.Supports"/> is asked in these words.
    /// </summary>
    public abstract PolicyRuleOperator Operator { get; }

    private protected PolicyRule(PolicyFact fact, string? message)
    {
        Fact = fact ?? throw new OrchestratorDomainException("Rule fact is required.");
        Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
    }

    public static ComparisonRule Equals(PolicyFact fact, string value, string? message = null) =>
        new(fact, PolicyComparison.Equals, value, message);

    public static MembershipRule OneOf(PolicyFact fact, IEnumerable<string> values, string? message = null) =>
        new(fact, [.. values], excluded: false, message);

    public static ComparisonRule AtLeast(PolicyFact fact, int value, string? message = null) =>
        new(fact, PolicyComparison.GreaterThanOrEqual, value.ToString(System.Globalization.CultureInfo.InvariantCulture), message);

    /// <summary>
    /// Evaluates this rule against the facts known about one intent. A missing fact yields
    /// <see cref="PolicyRuleOutcome.Indeterminate"/>, except for a <see cref="PresenceRule"/>, which a missing fact
    /// answers.
    /// </summary>
    public abstract PolicyRuleOutcome Evaluate(PolicyFacts facts);

    /// <summary>
    /// The rule as one line, such as <c>environment.stage Equals prod</c>, for an audit payload, a finding or a hash.
    /// </summary>
    public sealed override string ToString() => Describe();

    /// <inheritdoc cref="ToString"/>
    private protected abstract string Describe();

    /// <summary>What a developer should be told when this rule blocks their request.</summary>
    public string Explain() => Message ?? $"Requires {ToString()}.";

    /// <summary>Refuses an operator the fact's values cannot be compared by, once the type's fields are set.</summary>
    private protected void EnsureSupported()
    {
        if (!Fact.Supports(Operator))
        {
            throw new OrchestratorDomainException(
                $"Operator '{Operator}' cannot be applied to '{Fact.Field}', whose value is {Fact.ValueType}.");
        }
    }

    // ── Shared by the types that compare a value ──

    /// <summary>
    /// The fact's values. Null where the fact was not supplied or one of its values is unknown, which leaves the rule
    /// undecided.
    /// </summary>
    private protected IReadOnlyList<string>? Supplied(PolicyFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (!facts.TryGetAll(Fact, out var values) || values.Any(value => value is null))
            return null;

        return [.. values.OfType<string>()];
    }

    /// <summary>
    /// Satisfied if any member satisfies it. Otherwise undecided if any member was, and violated only when every member
    /// was.
    /// </summary>
    private protected static PolicyRuleOutcome AnyOf(IEnumerable<string> values, Func<string, PolicyRuleOutcome> outcomeFor)
    {
        var outcome = PolicyRuleOutcome.Violated;

        foreach (var value in values)
        {
            switch (outcomeFor(value))
            {
                case PolicyRuleOutcome.Satisfied:
                    return PolicyRuleOutcome.Satisfied;
                case PolicyRuleOutcome.Indeterminate:
                    outcome = PolicyRuleOutcome.Indeterminate;
                    break;
            }
        }

        return outcome;
    }

    private protected static PolicyRuleOutcome Negate(PolicyRuleOutcome outcome) => outcome switch
    {
        PolicyRuleOutcome.Satisfied => PolicyRuleOutcome.Violated,
        PolicyRuleOutcome.Violated => PolicyRuleOutcome.Satisfied,
        _ => outcome
    };

    private protected static PolicyRuleOutcome Satisfied(bool satisfied) =>
        satisfied ? PolicyRuleOutcome.Satisfied : PolicyRuleOutcome.Violated;

    /// <summary>
    /// <paramref name="value"/> in the spelling the fact is supplied with, such as a stage's value for its alias.
    /// Refused, naming the form, where the fact's values have a form and the value is not of it. Refused as well where
    /// it names an entity.
    /// </summary>
    private protected static string Canonical(PolicyFact fact, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new OrchestratorDomainException($"A value is required for a rule on '{fact.Field}'.");

        var trimmed = value.Trim();
        var canonical = fact.ValueForm is { } form
            ? fact.Canonical(trimmed)
              ?? throw new OrchestratorDomainException($"'{trimmed}' is not a value of {fact.Field}, which is {form}.")
            : trimmed;

        EnsureNoPrincipalReference(fact, canonical);
        return canonical;
    }

    /// <summary>
    /// Rejects a value that names a principal or any other entity, written as a <c>type:id</c> reference or as a bare
    /// id pasted from a UI.
    /// </summary>
    private protected static void EnsureNoPrincipalReference(PolicyFact fact, string value)
    {
        if (Guid.TryParse(value, out _))
        {
            throw new OrchestratorDomainException(
                $"Rule value '{value}' for '{fact.Field}' is an entity id. A policy rule states a " +
                "condition on facts, never an identity — scope the policy with PolicyScope instead, " +
                "or express the requirement as a permission a principal must hold.");
        }

        if (!EntityRef.TryParse(value, out var reference))
            return;

        var isPrincipal = PrincipalTypes.Contains(reference.Type, StringComparer.OrdinalIgnoreCase);

        throw new OrchestratorDomainException(
            isPrincipal
                ? $"Rule value '{value}' for '{fact.Field}' names a principal. Policy expresses " +
                  "conditions, not access-control lists — state the permission the principal must " +
                  "hold and let RBAC and ownership decide who holds it."
                : $"Rule value '{value}' for '{fact.Field}' is an entity reference. Scope the " +
                  "policy with PolicyScope instead of naming entities inside a condition.");
    }
}
