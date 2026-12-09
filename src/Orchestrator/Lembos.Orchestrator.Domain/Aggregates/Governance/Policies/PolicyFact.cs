using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Dimension = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.SlotDimension;
using Stage = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.EnvironmentStage;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// A fact about the intent being evaluated that a <see cref="PolicyRule"/> may address. A closed set: the constructor
/// is private, so only the facts declared here exist.
/// </summary>
/// <remarks>
/// Every entry is a promise that the evaluation supplies that value. A condition this list cannot express belongs in
/// an external evaluator (<see cref="PolicyVersion.ExternalEvaluatorRef"/>), not in a new fact that nothing supplies.
/// </remarks>
public sealed class PolicyFact : ValueObject
{
    // ── Environment ──
    public static readonly PolicyFact EnvironmentStage = new("environment.stage", PolicyFactValueType.Text);
    public static readonly PolicyFact EnvironmentType = new("environment.type", PolicyFactValueType.Text);

    // ── Component being acted on ──
    // No component.type or resource.type: a component's or a resource's type is its blueprint, which a policy
    // names through its scope rather than reads as a string.
    public static readonly PolicyFact ComponentLifecycle = new("component.lifecycle", PolicyFactValueType.Text);

    // ── The work at an instance ──

    /// <summary>Whether the work returns a placement to an earlier deployment.</summary>
    public static readonly PolicyFact InstanceIsRollback = new("instance.is-rollback", PolicyFactValueType.Boolean);

    /// <summary>
    /// <c>apply</c> or <c>destroy</c>. Work at every instance is evaluated at BeforeDeploy, teardowns included, so this is
    /// how a rule tells work that builds something from work that takes it away.
    /// </summary>
    public static readonly PolicyFact InstanceOperation = new("instance.operation", PolicyFactValueType.Text);

    /// <summary>
    /// <c>component</c>, <c>resource</c>, <c>slot</c> or <c>foundation</c> — what the instance is an instance of. A
    /// policy scoped to an environment covers both of its levels; this is how a rule tells them apart.
    /// </summary>
    public static readonly PolicyFact InstanceType = new("instance.type", PolicyFactValueType.Text);

    /// <summary><c>helm</c> or <c>terraform</c> — the tool the instance's blueprint version chose (ADR012).</summary>
    public static readonly PolicyFact InstanceTool = new("instance.tool", PolicyFactValueType.Text);

    // ── Artifact provenance ──
    public static readonly PolicyFact ArtifactIsSigned = new("artifact.is-signed", PolicyFactValueType.Boolean);
    public static readonly PolicyFact ArtifactHasSbom = new("artifact.has-sbom", PolicyFactValueType.Boolean);
    public static readonly PolicyFact ArtifactSourceRepository = new("artifact.source-repository", PolicyFactValueType.Text);

    // No approval facts. How many people must agree, and what they must hold, is a requirement the work collects
    // (PolicyApprovalRequirement) rather than a fact a rule compares: when policy is judged nobody has approved
    // anything, so a rule reading an approval count refused every intent it covered.

    // No change-window facts. A window is judged on the clock where something runs on a schedule, and nothing
    // does yet; a request-time reading would decide the same intent differently on a retry.

    // ── Where the work lands ──

    /// <summary>
    /// Every dimension of the slot the intent lands in, each as <c>key=value</c>: <c>country=DE</c>,
    /// <c>region=eu-west-1</c>. A set: a rule holds where any member meets it, and a negated rule where none does.
    /// </summary>
    public static readonly PolicyFact SlotDimension = new("instance.slot-dimension", PolicyFactValueType.Text, isSet: true);
    // No target facts yet. The slot's target is bound when the slot is realised, so its provider and region are a
    // gather away when a rule wants them.

    private static readonly IReadOnlyList<PolicyFact> All =
    [
        EnvironmentStage, EnvironmentType, ComponentLifecycle, InstanceIsRollback,
        InstanceOperation, InstanceType, InstanceTool, ArtifactIsSigned, ArtifactHasSbom,
        ArtifactSourceRepository, SlotDimension
    ];

    public string Field { get; private set; } = null!;
    public PolicyFactValueType ValueType { get; private set; }

    /// <summary>
    /// Whether the fact is supplied as a set of values rather than one. <see cref="ValueType"/> is each member's.
    /// </summary>
    public bool IsSet { get; private set; }

    // EF Core
    private PolicyFact() { }

    private PolicyFact(string field, PolicyFactValueType valueType, bool isSet = false)
    {
        Field = field;
        ValueType = valueType;
        IsSet = isSet;
    }

    public static IReadOnlyList<PolicyFact> GetAll() => All;

    /// <summary>
    /// Every value the fact is ever supplied with, where that is a closed set. Null where the set is open (a
    /// repository, a region, a blueprint's name) or the fact is not text.
    /// </summary>
    public IReadOnlyList<string>? AllowedValues => Field switch
    {
        "environment.stage" => [.. Stage.GetAll().Select(stage => stage.Value)],
        "environment.type" => Enum.GetNames<EnvironmentType>(),
        "component.lifecycle" => [.. LifecycleStage.GetAll().Select(stage => stage.Value)],
        "instance.operation" => [.. Enum.GetValues<InstanceOperation>().Select(ValueOf)],
        "instance.type" => [.. Enum.GetValues<InstanceType>().Select(ValueOf)],
        "instance.tool" => [.. Enum.GetValues<BlueprintToolType>().Select(ValueOf)],
        _ => null
    };

    /// <summary>
    /// <paramref name="value"/> in the spelling the fact is supplied with: a stage's alias becomes its value, any
    /// casing becomes the set's, and a dimension loses its spaces. Null where the value is not of
    /// <see cref="ValueForm"/>. An open fact keeps every value as it is.
    /// </summary>
    public string? Canonical(string value) => Field switch
    {
        "environment.stage" => Stage.TryParse(value, out var stage) ? stage.Value : null,
        "component.lifecycle" => LifecycleStage.TryParse(value, out var lifecycle) ? lifecycle.Value : null,
        "instance.slot-dimension" => Dimension.TryParse(value, out var dimension) ? dimension.ToString() : null,
        _ => AllowedValues is { } allowed
            ? allowed.FirstOrDefault(candidate => string.Equals(candidate, value.Trim(), StringComparison.OrdinalIgnoreCase))
            : value
    };

    /// <summary>What <see cref="Canonical"/> accepts, for a refusal to name — null where it accepts anything.</summary>
    public string? ValueForm => AllowedValues is { } allowed
        ? $"one of: {string.Join(", ", allowed)}"
        : Field == "instance.slot-dimension"
            ? "a slot dimension written key=value"
            : null;

    /// <summary>The one spelling of the work's operation as the <see cref="InstanceOperation"/> fact.</summary>
    public static string ValueOf(InstanceOperation operation) => operation.ToString().ToLowerInvariant();

    /// <summary>The spelling of what the instance is of, as the <see cref="InstanceType"/> fact.</summary>
    public static string ValueOf(InstanceType type) => type.ToString().ToLowerInvariant();

    /// <summary>The spelling of the instance's tool, as the <see cref="InstanceTool"/> fact.</summary>
    public static string ValueOf(BlueprintToolType tool) => tool.ToString().ToLowerInvariant();

    public override string ToString() => Field;

    public static bool TryParse(string? value, out PolicyFact result)
    {
        result = null!;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        var match = All.FirstOrDefault(fact =>
            string.Equals(fact.Field, value.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match is null)
            return false;

        result = match;
        return true;
    }

    public static PolicyFact Parse(string value) =>
        TryParse(value, out var result)
            ? result
            : throw new OrchestratorDomainException(
                $"'{value}' is not a known policy fact. Add it to PolicyFact, or use an " +
                "external evaluator for conditions this vocabulary cannot express.");

    /// <summary>Whether <paramref name="ruleOperator"/> makes sense for this fact's value type.</summary>
    public bool Supports(PolicyRuleOperator ruleOperator) => ruleOperator switch
    {
        PolicyRuleOperator.GreaterThan or
        PolicyRuleOperator.GreaterThanOrEqual or
        PolicyRuleOperator.LessThan or
        PolicyRuleOperator.LessThanOrEqual => ValueType == PolicyFactValueType.Number,

        PolicyRuleOperator.Matches => ValueType == PolicyFactValueType.Text,

        PolicyRuleOperator.In or
        PolicyRuleOperator.NotIn => ValueType != PolicyFactValueType.Boolean,

        _ => true
    };

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Field;
    }
}
