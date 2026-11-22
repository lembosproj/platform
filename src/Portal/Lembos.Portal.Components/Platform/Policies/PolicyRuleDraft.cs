using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Platform.Policies;

/// <summary>
/// A rule or condition that is being written in its sheet. It is sent as its type's member of the rule input. There is
/// one class for each type, named as the schema names it, and that type's fields component edits it.
/// </summary>
public abstract class PolicyRuleDraft
{
    /// <summary>The rule types, as the schema names them and the sheet offers them.</summary>
    public static IReadOnlyList<string> Types { get; } = ["Presence", "Comparison", "Membership", "Pattern"];

    /// <summary>The comparisons, as the schema names them.</summary>
    public static IReadOnlyList<string> Comparisons { get; } =
        ["Equals", "NotEquals", "GreaterThan", "GreaterThanOrEqual", "LessThan", "LessThanOrEqual"];

    public string? Fact { get; set; }

    /// <summary>What somebody it refuses is told. A condition refuses nobody, so it is never sent with one.</summary>
    public string? Message { get; set; }

    /// <summary>Its type. It is also the member it is sent as.</summary>
    public abstract string Type { get; }

    /// <summary>The operator it reads as. A fact says whether it supports that operator.</summary>
    public abstract string Operator { get; }

    /// <summary>The rule as the server takes it, with its message left out for a condition.</summary>
    public abstract PolicyRuleInput ToInput(bool withMessage);

    /// <summary>
    /// The rule types a fact supports, read from the operators it lists: a presence rule when it takes <c>Exists</c>, a
    /// comparison when it takes any of the <see cref="Comparisons"/>, a membership when it takes <c>In</c>, and a
    /// pattern when it takes <c>Matches</c>.
    /// </summary>
    public static IReadOnlyList<string> TypesFor(IReadOnlyList<string> operators) =>
    [
        .. Types.Where(type => type switch
        {
            "Presence" => operators.Contains("Exists"),
            "Comparison" => operators.Any(Comparisons.Contains),
            "Membership" => operators.Contains("In"),
            _ => operators.Contains("Matches")
        })
    ];

    /// <summary>
    /// A draft of <paramref name="type"/> with the fact and message of <paramref name="from"/>. It keeps what
    /// <paramref name="from"/> compared when the new type compares the same thing: a value becomes a set of one, and a
    /// set's first value becomes a value.
    /// </summary>
    public static PolicyRuleDraft For(string? type, PolicyRuleDraft? from = null)
    {
        PolicyRuleDraft draft = type switch
        {
            "Presence" => new PresenceRuleDraft(),
            "Membership" => new MembershipRuleDraft
            {
                Values = from switch
                {
                    MembershipRuleDraft membership => [.. membership.Values],
                    ComparisonRuleDraft { Value: { Length: > 0 } value } => [value],
                    _ => []
                }
            },
            "Pattern" => new PatternRuleDraft { Pattern = (from as ComparisonRuleDraft)?.Value },
            _ => new ComparisonRuleDraft
            {
                Value = from switch
                {
                    ComparisonRuleDraft comparison => comparison.Value,
                    MembershipRuleDraft membership => membership.Values.FirstOrDefault(),
                    _ => null
                }
            }
        };

        draft.Fact = from?.Fact;
        draft.Message = from?.Message;
        return draft;
    }

    /// <summary>A draft of a rule as the version has it.</summary>
    public static PolicyRuleDraft From(IPolicyRuleFields rule)
    {
        PolicyRuleDraft draft = rule switch
        {
            IPresenceRuleFields presence => new PresenceRuleDraft { Present = presence.Present },
            IComparisonRuleFields comparison => new ComparisonRuleDraft
            {
                Comparison = comparison.Comparison,
                Value = comparison.Value
            },
            IMembershipRuleFields membership => new MembershipRuleDraft
            {
                Values = [.. membership.Values],
                Excluded = membership.Excluded
            },
            IPatternRuleFields pattern => new PatternRuleDraft { Pattern = pattern.Pattern },
            _ => For(rule.Type)
        };

        draft.Fact = rule.Fact;
        draft.Message = rule.Message;
        return draft;
    }

    /// <summary>A value as it is sent: trimmed, and empty when left empty, so the server's refusal names it.</summary>
    protected static string Given(string? value) => value?.Trim() ?? string.Empty;

    protected string? MessageFor(bool withMessage) =>
        withMessage && !string.IsNullOrWhiteSpace(Message) ? Message.Trim() : null;
}

/// <summary>That the fact is given, or that it is not. There is nothing to compare.</summary>
public sealed class PresenceRuleDraft : PolicyRuleDraft
{
    public bool Present { get; set; } = true;

    public override string Type => "Presence";

    public override string Operator => Present ? "Exists" : "NotExists";

    public override PolicyRuleInput ToInput(bool withMessage) => new()
    {
        Presence = new PresenceRuleInput { Fact = Given(Fact), Present = Present, Message = MessageFor(withMessage) }
    };
}

/// <summary>How the fact compares to one value. Its <see cref="Comparison"/> is also its operator.</summary>
public sealed class ComparisonRuleDraft : PolicyRuleDraft
{
    public string Comparison { get; set; } = "Equals";

    public string? Value { get; set; }

    public override string Type => "Comparison";

    public override string Operator => Comparison;

    public override PolicyRuleInput ToInput(bool withMessage) => new()
    {
        Comparison = new ComparisonRuleInput
        {
            Fact = Given(Fact),
            Comparison = Comparison,
            Value = Given(Value),
            Message = MessageFor(withMessage)
        }
    };
}

/// <summary>Whether the fact is one of a set of values, or none of them.</summary>
public sealed class MembershipRuleDraft : PolicyRuleDraft
{
    public List<string> Values { get; set; } = [];

    public bool Excluded { get; set; }

    public override string Type => "Membership";

    public override string Operator => Excluded ? "NotIn" : "In";

    public override PolicyRuleInput ToInput(bool withMessage) => new()
    {
        Membership = new MembershipRuleInput
        {
            Fact = Given(Fact),
            Values = [.. Values.Select(value => value.Trim()).Where(value => value.Length > 0)],
            Excluded = Excluded,
            Message = MessageFor(withMessage)
        }
    };
}

/// <summary>Whether a text fact matches a pattern.</summary>
public sealed class PatternRuleDraft : PolicyRuleDraft
{
    public string? Pattern { get; set; }

    public override string Type => "Pattern";

    public override string Operator => "Matches";

    public override PolicyRuleInput ToInput(bool withMessage) => new()
    {
        Pattern = new PatternRuleInput { Fact = Given(Fact), Pattern = Given(Pattern), Message = MessageFor(withMessage) }
    };
}
