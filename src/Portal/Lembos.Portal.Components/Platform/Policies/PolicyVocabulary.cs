using System.Text.RegularExpressions;
using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Platform.Policies;

/// <summary>The policy vocabulary: the names a form or filter sends, and how each word reads.</summary>
public static partial class PolicyVocabulary
{
    // The lists a filter or a form offers: the names an argument takes, in the schema's order.
    public static IReadOnlyList<string> Categories { get; } = Enum.GetNames<PolicyCategory>();

    public static IReadOnlyList<string> Phases { get; } = Enum.GetNames<PolicyEvaluationPhase>();

    public static IReadOnlyList<string> Enforcements { get; } = Enum.GetNames<PolicyEnforcement>();

    public static IReadOnlyList<string> Statuses { get; } = Enum.GetNames<PolicyStatus>();

    /// <summary>
    /// The entity types a scope can govern, in kebab-case as the domain stores them. An empty scope governs every type,
    /// which is what a platform-wide guardrail wants.
    /// </summary>
    public static IReadOnlyList<string> GovernedTypes { get; } =
        ["component", "resource", "environment", "environment-instance", "execution-target", "release"];

    /// <summary>"ReleaseGuard" → "Release guard". The enum names are PascalCase and read as code otherwise.</summary>
    public static string Label(string? value) =>
        value is null ? string.Empty : Words().Replace(value, " $1").Trim() is { Length: > 0 } spaced
            ? char.ToUpperInvariant(spaced[0]) + spaced[1..].ToLowerInvariant()
            : value;

    /// <inheritdoc cref="Label(string?)"/>
    public static string Label(Enum? value) => Label(value?.ToString());

    /// <summary>The disciplines a destination's queue can run by, as the server names them (ADR015).</summary>
    public static IReadOnlyList<string> QueueDisciplines { get; } = ["NewestWins", "InOrder", "Alongside"];

    /// <summary>
    /// An operator as a rule reads aloud — "environment.stage is prod" — rather than as the schema names it. The rule's
    /// type decides whether a value follows.
    /// </summary>
    /// <remarks>
    /// A set fact reads "has". The server holds a rule on a set fact when any of its values meets the rule, and a
    /// negated rule when none of them does. So "instance.slot-dimension is country=DE" would describe a slot with only
    /// one dimension.
    /// </remarks>
    public static string Operator(string? op, bool isSet = false) => (op, isSet) switch
    {
        ("Equals", true) => "has",
        ("NotEquals", true) => "does not have",
        ("In", true) => "has one of",
        ("NotIn", true) => "has none of",
        ("Matches", true) => "has one matching",
        ("Exists", true) => "has any",
        ("NotExists", true) => "has none",
        ("Equals", _) => "is",
        ("NotEquals", _) => "is not",
        ("In", _) => "is one of",
        ("NotIn", _) => "is none of",
        ("GreaterThan", _) => "is more than",
        ("GreaterThanOrEqual", _) => "is at least",
        ("LessThan", _) => "is less than",
        ("LessThanOrEqual", _) => "is at most",
        ("Matches", _) => "matches",
        ("Exists", _) => "is given",
        ("NotExists", _) => "is not given",
        _ => op ?? string.Empty
    };

    /// <summary>What a queue discipline does to releases of one subject meeting at a destination.</summary>
    public static string ExplainQueue(string? discipline) => discipline switch
    {
        "NewestWins" => "A newer release supersedes every one waiting.",
        "InOrder" => "Each waiting release goes in turn, oldest first.",
        "Alongside" => "No queue: releases of one subject deploy together.",
        _ => "Not set: newest wins, unless a narrower policy says otherwise."
    };

    public static string ExplainEnforcement(PolicyEnforcement? enforcement) => enforcement switch
    {
        PolicyEnforcement.Enforce => "A failing rule refuses the act.",
        PolicyEnforcement.Warn => "A failing rule is reported, and the act goes ahead once someone approves it.",
        PolicyEnforcement.Audit => "A failing rule is recorded and nobody is told at the time.",
        null => string.Empty
    };

    /// <summary>The explanation for an enforcement the new-version form holds by name.</summary>
    public static string ExplainEnforcement(string? enforcement) =>
        ExplainEnforcement(Enum.TryParse<PolicyEnforcement>(enforcement, out var parsed) ? parsed : null);

    public static string ExplainPhase(PolicyEvaluationPhase? phase) => phase switch
    {
        PolicyEvaluationPhase.PlanTime => "Checked of each plan once it is made.",
        PolicyEvaluationPhase.PreDeploy => "Checked when a rollout is asked for, and again of each plan before it applies.",
        PolicyEvaluationPhase.PromotionTime => "Checked when a release goes into an environment.",
        PolicyEvaluationPhase.DecommissionTime => "Checked when a teardown is asked for, and again of its plan before it destroys.",
        null => string.Empty
    };

    /// <summary>The explanation for a phase the new-version form holds by name.</summary>
    public static string ExplainPhase(string? phase) =>
        ExplainPhase(Enum.TryParse<PolicyEvaluationPhase>(phase, out var parsed) ? parsed : null);

    /// <summary>Who may agree: distinct people, and never the person who asked for the work (ADR006).</summary>
    public const string ApproversHelp = "Distinct people, never the person who asked";

    public static string Scope(IReadOnlyList<string>? types, IReadOnlyList<string>? specific) =>
        (types?.Count ?? 0, specific?.Count ?? 0) switch
        {
            (0, 0) => "everything",
            (_, 0) => string.Join(", ", types!),
            (0, var named) => $"{named} named entit{(named == 1 ? "y" : "ies")}",
            var (_, named) => $"{string.Join(", ", types!)} · {named} named"
        };

    [GeneratedRegex("(?<=[a-z])([A-Z])")]
    private static partial Regex Words();
}
