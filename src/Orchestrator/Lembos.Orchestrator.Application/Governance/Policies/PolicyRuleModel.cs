using Lembos.Core;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Governance.Policies;

// ── Read models ──

/// <summary>
/// One rule or condition of a policy version, read with a fragment per type: that its fact is given, how it compares
/// to a value, whether it is one of a set, or whether it matches a pattern.
/// </summary>
/// <param name="Type">
/// A <c>PolicyRuleType</c>: <c>Presence</c>, <c>Comparison</c>, <c>Membership</c> or <c>Pattern</c>.
/// </param>
/// <param name="Fact">A known fact field, for example <c>environment.stage</c>.</param>
/// <param name="Operator">
/// How the rule reads, for example <c>Equals</c>, <c>In</c> or <c>Exists</c>. It is worked out from the fields of the
/// rule's type, so that every reader words each rule in the same way.
/// </param>
/// <param name="Message">
/// What the rule tells somebody it refuses. A condition refuses nobody, so it has no message.
/// </param>
public abstract record PolicyRuleModel(string Type, string Fact, string Operator, string? Message);

/// <param name="Present">True where the fact must be given; false where it must be absent or empty.</param>
public sealed record PresenceRuleModel(string Fact, string Operator, string? Message, bool Present)
    : PolicyRuleModel(nameof(PolicyRuleType.Presence), Fact, Operator, Message);

/// <param name="Comparison">A <c>PolicyComparison</c>: <c>Equals</c>, <c>NotEquals</c>, <c>GreaterThan</c>, … .</param>
/// <param name="Value">The value compared to, in the spelling the fact is supplied with.</param>
public sealed record ComparisonRuleModel(string Fact, string Operator, string? Message, string Comparison, string Value)
    : PolicyRuleModel(nameof(PolicyRuleType.Comparison), Fact, Operator, Message);

/// <param name="Values">The set, each in the spelling the fact is supplied with.</param>
/// <param name="Excluded">True where the fact must be none of the values; false where it must be one of them.</param>
public sealed record MembershipRuleModel(
    string Fact, string Operator, string? Message, IReadOnlyList<string> Values, bool Excluded)
    : PolicyRuleModel(nameof(PolicyRuleType.Membership), Fact, Operator, Message);

/// <param name="Pattern">What the fact must match, where <c>*</c> matches any sequence of characters.</param>
public sealed record PatternRuleModel(string Fact, string Operator, string? Message, string Pattern)
    : PolicyRuleModel(nameof(PolicyRuleType.Pattern), Fact, Operator, Message);

// ── Inputs ──
//
// A rule on the way in: an object with exactly one member set, named for its type —
// `{ membership: { fact: "environment.stage", values: ["prod"] } }`. The schema says so with @oneOf, configured in the
// GraphQL project because this layer references no transport; the mapping below refuses any other count as well.
//
// A rule value may never name a principal or any entity, which the domain refuses. Restricting who belongs in RBAC and
// ownership; restricting what must be true belongs here.

/// <summary>One rule or condition: exactly one member set, named for its type.</summary>
public sealed record PolicyRuleInput(
    PresenceRuleInput? Presence = null,
    ComparisonRuleInput? Comparison = null,
    MembershipRuleInput? Membership = null,
    PatternRuleInput? Pattern = null);

/// <param name="Present">True where the fact must be given; false where it must be absent or empty.</param>
public sealed record PresenceRuleInput(string Fact, bool Present = true, string? Message = null);

/// <param name="Comparison">
/// <c>Equals</c> or <c>NotEquals</c>, or for a number fact <c>GreaterThan</c>, <c>GreaterThanOrEqual</c>,
/// <c>LessThan</c> or <c>LessThanOrEqual</c>.
/// </param>
public sealed record ComparisonRuleInput(string Fact, [property: AcceptedValues(typeof(PolicyComparison))] string Comparison, string Value, string? Message = null);

/// <param name="Excluded">True where the fact must be none of the values; false where it must be one of them.</param>
public sealed record MembershipRuleInput(
    string Fact, IReadOnlyList<string> Values, bool Excluded = false, string? Message = null);

/// <param name="Pattern">What a text fact must match, where <c>*</c> matches any sequence of characters.</param>
public sealed record PatternRuleInput(string Fact, string Pattern, string? Message = null);

/// <summary>
/// Turns rules from the wire into domain rules through the rules' own constructors, and turns domain rules back into
/// read models for the wire.
/// </summary>
public static class PolicyRuleMapping
{
    internal static IReadOnlyList<PolicyRule> ToRules(IReadOnlyList<PolicyRuleInput>? inputs) =>
        inputs is null or [] ? [] : [.. inputs.Select(ToRule)];

    internal static PolicyRule ToRule(PolicyRuleInput input)
    {
        var given = new object?[] { input.Presence, input.Comparison, input.Membership, input.Pattern }
            .Count(member => member is not null);

        if (given != 1)
        {
            throw new OrchestratorDomainException(
                $"A rule is given as one type, and {(given == 0 ? "none was given" : $"{given} were given")}.");
        }

        if (input.Presence is { } presence)
            return new PresenceRule(FactOf(presence.Fact), presence.Present, presence.Message);

        if (input.Comparison is { } comparison)
        {
            return new ComparisonRule(
                FactOf(comparison.Fact),
                RequestMapping.ToEnum<PolicyComparison>(comparison.Comparison, "comparison"),
                comparison.Value,
                comparison.Message);
        }

        if (input.Membership is { } membership)
            return new MembershipRule(FactOf(membership.Fact), membership.Values, membership.Excluded, membership.Message);

        var pattern = input.Pattern!;
        return new PatternRule(FactOf(pattern.Fact), pattern.Pattern, pattern.Message);
    }

    public static PolicyRuleModel ToModel(PolicyRule rule) => rule switch
    {
        PresenceRule presence => new PresenceRuleModel(
            rule.Fact.Field, rule.Operator.ToString(), rule.Message, presence.Present),
        ComparisonRule comparison => new ComparisonRuleModel(
            rule.Fact.Field, rule.Operator.ToString(), rule.Message, comparison.Comparison.ToString(), comparison.Value),
        MembershipRule membership => new MembershipRuleModel(
            rule.Fact.Field, rule.Operator.ToString(), rule.Message, membership.Values, membership.Excluded),
        PatternRule pattern => new PatternRuleModel(rule.Fact.Field, rule.Operator.ToString(), rule.Message, pattern.Pattern),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(rule.Type)} rule.")
    };

    private static PolicyFact FactOf(string field) =>
        PolicyFact.TryParse(field, out var fact)
            ? fact
            : throw new OrchestratorDomainException(
                $"'{field}' is not a known policy fact. A rule may only address a fact something actually supplies; "
                + "see the policy-facts query for the vocabulary.");
}
