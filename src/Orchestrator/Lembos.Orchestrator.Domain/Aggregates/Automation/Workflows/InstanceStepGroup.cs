using Lembos.Core;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Steps that work on one instance with one tool (ADR012): the instance and the versions it was asked with. Its first
/// step works out the target, state and input values when the group starts.
/// </summary>
/// <remarks>
/// The target and state can change between the request and the start, so working them out is a step of its own, with a
/// report that says what it found.
/// </remarks>
public abstract class InstanceStepGroup : StepGroup
{
    public InstanceType Level { get; private set; }

    /// <summary>
    /// The instance it works on: a component's or resource's instance in a slot, the environment's foundation, or a
    /// slot. Null only for a release's group at a destination it has not entered yet: the placement there is made, or
    /// found, when it is entered.
    /// </summary>
    public EntityRef? InstanceRef { get; private set; }

    public EntityRef EnvironmentRef { get; private set; } = null!;

    /// <summary>
    /// The slot the instance is in, or the slot itself. A foundation is under every slot, so for a foundation this is
    /// the slot whose targets and values it uses; every slot in one environment-level group gives the same ones
    /// (ADR011).
    /// </summary>
    public string SlotName { get; private set; } = null!;

    public BlueprintToolType Tool { get; private set; }

    public EntityRef BlueprintVersionRef { get; private set; } = null!;

    public EntityRef? EnvironmentVersionRef { get; private set; }

    public EntityRef? SpecVersionRef { get; private set; }

    // EF Core
    protected InstanceStepGroup() { }

    /// <param name="after">The other groups it waits for. Its workflow adds the gate, where it has one.</param>
    /// <param name="key">
    /// Its key where its workflow works in several environments, which the slot alone would not tell apart; otherwise
    /// the key comes from its level and slot.
    /// </param>
    protected InstanceStepGroup(
        StepGroupType type,
        InstanceType level,
        EntityRef? instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef,
        string label,
        IReadOnlyList<Step> steps,
        IReadOnlyList<string>? after = null,
        string? key = null)
        : base(type, key ?? KeyOf(level, slotName), label, steps, after)
    {
        ArgumentNullException.ThrowIfNull(blueprintVersionRef);

        if (environmentRef?.Type != DeliveryEntityTypes.Environment)
            throw new OrchestratorDomainException("A step group works on an instance in an environment.");

        Level = level;
        InstanceRef = instanceRef;
        EnvironmentRef = environmentRef;
        SlotName = SlotOf(level, slotName);
        Tool = tool;
        BlueprintVersionRef = blueprintVersionRef;
        EnvironmentVersionRef = environmentVersionRef;
        SpecVersionRef = specVersionRef;
    }

    public override EntityRef? Holds => InstanceRef;

    /// <summary>The instance it works on; refused for a release's group before its destination is entered.</summary>
    public EntityRef RequireInstance() =>
        InstanceRef ?? throw new OrchestratorDomainException(
            $"Group '{Key}' has no instance yet, because its destination has not been entered.");

    internal void Bind(EntityRef instanceRef)
    {
        ArgumentNullException.ThrowIfNull(instanceRef);

        if (InstanceRef == instanceRef)
            return;
        if (InstanceRef is not null)
            throw new OrchestratorDomainException($"Group '{Key}' already has another instance.");

        InstanceRef = instanceRef;
    }

    /// <summary>The step whose report holds what the change half must match: the plan, or the diff.</summary>
    public string PlanningStep => Tool == BlueprintToolType.Helm ? Keys.Diff : Keys.Plan;

    public virtual string ChangingStep => Tool == BlueprintToolType.Helm ? Keys.Upgrade : Keys.Apply;

    /// <summary>The step after the change: what the instance published is read, or the instance is ended.</summary>
    public virtual string ReadingStep => Tool == BlueprintToolType.Helm ? Keys.Status : Keys.Outputs;

    protected static string SlotOf(InstanceType level, string slotName) =>
        string.IsNullOrWhiteSpace(slotName)
            ? throw new OrchestratorDomainException($"{Article.CapitalBefore(level)} step group must name its slot.")
            : slotName.Trim().ToLowerInvariant();

    /// <summary>
    /// <c>foundation</c>, or <c>slot-</c> and the slot's name. One workflow works on an instance once, so the key is
    /// unique within it.
    /// </summary>
    private static string KeyOf(InstanceType level, string slotName) =>
        level == InstanceType.Foundation ? "foundation" : $"slot-{SlotOf(level, slotName)}";

    protected static string ApplyLabelOf(InstanceType level, string slotName) => level switch
    {
        InstanceType.Foundation => "Apply the foundation",
        InstanceType.Slot => $"Apply slot {SlotOf(level, slotName)}",
        _ => $"Apply in slot {SlotOf(level, slotName)}"
    };

    protected static IReadOnlyList<Step> ApplySteps(BlueprintToolType tool, bool onlyPlans)
    {
        List<(string Key, WorkflowStepType Type, string Label)> steps = tool == BlueprintToolType.Helm
            ?
            [
                (Keys.Resolve, WorkflowStepType.ResolveConfiguration, "Resolve"),
                (Keys.Init, WorkflowStepType.Init, "Init"),
                (Keys.Render, WorkflowStepType.Render, "Render"),
                (Keys.Diff, WorkflowStepType.Diff, "Diff"),
                (Keys.Policy, WorkflowStepType.EvaluatePolicy, "Policy"),
                (Keys.Upgrade, WorkflowStepType.Upgrade, "Upgrade"),
                (Keys.Status, WorkflowStepType.ReadStatus, "Status")
            ]
            :
            [
                (Keys.Resolve, WorkflowStepType.ResolveConfiguration, "Resolve"),
                (Keys.Init, WorkflowStepType.Init, "Init"),
                (Keys.Plan, WorkflowStepType.Plan, "Plan"),
                (Keys.Policy, WorkflowStepType.EvaluatePolicy, "Policy"),
                (Keys.Apply, WorkflowStepType.Apply, "Apply"),
                (Keys.Outputs, WorkflowStepType.ReadOutputs, "Outputs")
            ];

        if (onlyPlans)
            steps = [.. steps.TakeWhile(step => step.Key != Keys.Upgrade && step.Key != Keys.Apply)];

        return Chain(steps);
    }

    protected static IReadOnlyList<Step> Chain(IReadOnlyList<(string Key, WorkflowStepType Type, string Label)> steps) =>
    [
        .. steps.Select((step, index) =>
            new Step(step.Key, step.Type, step.Label, index == 0 ? null : [steps[index - 1].Key]))
    ];
}

/// <summary>
/// Builds a blueprint version at one instance that is no component's: a resource's instance in a slot, the
/// environment's foundation, or a slot.
/// </summary>
public sealed class ProvisionStepGroup : InstanceStepGroup
{
    // EF Core
    private ProvisionStepGroup() { }

    /// <param name="after">The other groups it waits for: a slot's level waits for its foundation.</param>
    public ProvisionStepGroup(
        InstanceType level,
        EntityRef instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef,
        IReadOnlyList<string>? after = null)
        : base(
            StepGroupType.Provision, LevelOf(level), instanceRef ?? throw new ArgumentNullException(nameof(instanceRef)),
            environmentRef, slotName, tool, blueprintVersionRef, environmentVersionRef, specVersionRef,
            ApplyLabelOf(level, slotName), ApplySteps(tool, onlyPlans: false), after)
    {
    }

    private static InstanceType LevelOf(InstanceType level) =>
        level == InstanceType.Component
            ? throw new OrchestratorDomainException(
                "A component's build is deployed by a release step group, not a provision step group.")
            : level;
}

/// <summary>
/// Plans what a draft version would change at one built instance, and changes nothing (ADR012): its steps end at
/// plan-time policy.
/// </summary>
/// <remarks>A chart is previewed too: rendering it and comparing it with what is installed changes nothing.</remarks>
public sealed class PreviewStepGroup : InstanceStepGroup
{
    // EF Core
    private PreviewStepGroup() { }

    /// <param name="environmentVersionRef">The draft version it previews.</param>
    public PreviewStepGroup(
        InstanceType level,
        EntityRef instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef environmentVersionRef)
        : base(
            StepGroupType.Preview, LevelOf(level), instanceRef ?? throw new ArgumentNullException(nameof(instanceRef)),
            environmentRef, slotName, tool, blueprintVersionRef,
            environmentVersionRef ?? throw new ArgumentNullException(nameof(environmentVersionRef)), specVersionRef: null,
            LabelOf(level, slotName), ApplySteps(tool, onlyPlans: true))
    {
    }

    public override string ChangingStep =>
        throw new OrchestratorDomainException($"Group '{Key}' is a preview, and changes nothing.");

    public override string ReadingStep =>
        throw new OrchestratorDomainException($"Group '{Key}' is a preview, and publishes nothing.");

    private static InstanceType LevelOf(InstanceType level) =>
        level is InstanceType.Foundation or InstanceType.Slot
            ? level
            : throw new OrchestratorDomainException($"A draft version's preview plans an environment's levels, not {Article.Before(level)}.");

    private static string LabelOf(InstanceType level, string slotName) => level == InstanceType.Foundation
        ? "Preview the foundation"
        : $"Preview slot {SlotOf(level, slotName)}";
}

/// <summary>
/// Asks what changed outside Lembos at one component's or resource's instance since its tool last applied, and changes
/// nothing (ADR005): it works out what is deployed, prepares the tool's workspace, and asks the tool.
/// </summary>
public sealed class DriftCheckStepGroup : InstanceStepGroup
{
    // EF Core
    private DriftCheckStepGroup() { }

    public DriftCheckStepGroup(
        InstanceType level,
        EntityRef instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef)
        : base(
            StepGroupType.DriftCheck, LevelOf(level), instanceRef ?? throw new ArgumentNullException(nameof(instanceRef)),
            environmentRef, slotName, tool, blueprintVersionRef, environmentVersionRef, specVersionRef,
            $"Check slot {SlotOf(level, slotName)} for drift",
            Chain(
            [
                (Keys.Resolve, WorkflowStepType.ResolveConfiguration, "Resolve"),
                (Keys.Init, WorkflowStepType.Init, "Init"),
                (Keys.Drift, WorkflowStepType.CheckDrift, "Drift")
            ]))
    {
    }

    public override string ChangingStep =>
        throw new OrchestratorDomainException($"Group '{Key}' is a drift check, and changes nothing.");

    public override string ReadingStep =>
        throw new OrchestratorDomainException($"Group '{Key}' is a drift check, and publishes nothing.");

    private static InstanceType LevelOf(InstanceType level) =>
        level is InstanceType.Component or InstanceType.Resource
            ? level
            : throw new OrchestratorDomainException($"A drift check asks a component's or a resource's instance, not {Article.Before(level)}.");
}

/// <summary>
/// Deploys what a release ships at one component's or resource's instance; for a component, its build or the earlier
/// one a rollback returns to. It always changes the instance: a group that only plans is a preview.
/// </summary>
public sealed class ReleaseStepGroup : InstanceStepGroup
{
    // EF Core
    private ReleaseStepGroup() { }

    /// <param name="artifactRef">The build it deploys; only a component has one.</param>
    /// <param name="rollbackTo">For a rollback, the group execution that made the deployment it returns to.</param>
    public ReleaseStepGroup(
        InstanceType level,
        EntityRef instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef,
        EntityRef? artifactRef,
        EntityRef? rollbackTo = null)
        : this(
            level, instanceRef ?? throw new ArgumentNullException(nameof(instanceRef)), environmentRef, slotName, tool,
            blueprintVersionRef, environmentVersionRef, specVersionRef, artifactRef, rollbackTo, afterDestination: null,
            key: null)
    {
    }

    private ReleaseStepGroup(
        InstanceType level,
        EntityRef? instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef,
        EntityRef? artifactRef,
        EntityRef? rollbackTo,
        IReadOnlyList<string>? afterDestination,
        string? key)
        : base(
            StepGroupType.Release, LevelOf(level, artifactRef, rollbackTo), instanceRef, environmentRef, slotName, tool,
            blueprintVersionRef, environmentVersionRef, specVersionRef,
            rollbackTo is null ? ApplyLabelOf(level, slotName) : $"Roll back in slot {SlotOf(level, slotName)}",
            ApplySteps(tool, onlyPlans: false), afterDestination, key)
    {
        ArtifactRef = artifactRef;
        RollbackTo = rollbackTo;
    }

    /// <summary>
    /// Deploys at one slot of an environment a release enters, after the environment's entry gate: the placement there
    /// is made, or found, when the gate passes (<see cref="InstanceStepGroup.InstanceRef"/> is null until then).
    /// </summary>
    /// <param name="destination">The environment's entry gate, which the group follows.</param>
    /// <param name="after">The groups of the slots it depends on in the environment, which it also follows.</param>
    public static ReleaseStepGroup AtDestination(
        DestinationStepGroup destination,
        InstanceType level,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef specVersionRef,
        EntityRef? artifactRef = null,
        IReadOnlyList<string>? after = null)
    {
        ArgumentNullException.ThrowIfNull(destination);

        if (destination.Leaves || destination.Exits || destination.NodeKey is not { } node)
            throw new OrchestratorDomainException("In a release, a deploy group must come after the entry gate of an environment on its path.");

        return new ReleaseStepGroup(
            level, null, destination.EnvironmentRef, slotName, tool, blueprintVersionRef, environmentVersionRef,
            specVersionRef, artifactRef, rollbackTo: null, [destination.Key, .. after ?? []], KeyAt(node, slotName));
    }

    public static string KeyAt(string nodeKey, string slotName) => $"{nodeKey}/{SlotOf(InstanceType.Resource, slotName)}";

    /// <summary>The build a component's group deploys; null for any other instance.</summary>
    public EntityRef? ArtifactRef { get; private set; }

    /// <summary>
    /// For a rollback, what made the earlier deployment it returns to. Policy reads it as <c>instance.is-rollback</c>,
    /// and what is deployed when it is applied ends as rolled back.
    /// </summary>
    public EntityRef? RollbackTo { get; private set; }

    public bool IsRollback => RollbackTo is not null;

    private static InstanceType LevelOf(InstanceType level, EntityRef? artifactRef, EntityRef? rollbackTo)
    {
        if (level == InstanceType.Component && artifactRef?.Type != InfrastructureEntityTypes.Artifact)
            throw new OrchestratorDomainException("A component's step group names the build it deploys.");
        if (level != InstanceType.Component && artifactRef is not null)
            throw new OrchestratorDomainException($"{Article.CapitalBefore(level)} step group deploys no build. Only a component's does.");
        if (rollbackTo is not null && level != InstanceType.Component)
            throw new OrchestratorDomainException("Only a component's step group returns to an earlier deployment.");

        return level;
    }
}
