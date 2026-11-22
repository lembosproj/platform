using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>Destroys what is deployed at one instance with its tool, and ends the instance (ADR012).</summary>
/// <remarks>
/// There is no snapshot step. A module takes its own snapshot inside its destroy when it is handed
/// <c>retention.snapshotBeforeDestroy</c>. The platform takes none, so no step says it did.
/// </remarks>
public sealed class TeardownStepGroup : InstanceStepGroup
{
    // EF Core
    private TeardownStepGroup() { }

    /// <param name="snapshotBeforeDestroy">Whether the module is asked for a snapshot; only for a resource.</param>
    /// <param name="after">
    /// The groups of its workflow it waits for: a slot's drain, or every slot of an environment before the foundation
    /// they are built on.
    /// </param>
    public TeardownStepGroup(
        InstanceType level,
        EntityRef instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef,
        TimeSpan? grace = null,
        bool snapshotBeforeDestroy = false,
        IReadOnlyList<string>? after = null)
        : this(
            level, instanceRef, environmentRef, slotName, tool, blueprintVersionRef, environmentVersionRef, specVersionRef,
            grace, snapshotBeforeDestroy, after, entry: null)
    {
    }

    private TeardownStepGroup(
        InstanceType level,
        EntityRef instanceRef,
        EntityRef environmentRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef,
        TimeSpan? grace,
        bool snapshotBeforeDestroy,
        IReadOnlyList<string>? after,
        DestinationStepGroup? entry)
        : base(
            StepGroupType.Teardown, level, instanceRef ?? throw new ArgumentNullException(nameof(instanceRef)),
            environmentRef, slotName, tool, blueprintVersionRef, environmentVersionRef, specVersionRef,
            LabelOf(level, slotName), StepsFor(tool, GraceOf(grace)),
            entry is null ? after : [entry.Key, .. after ?? []],
            entry is null ? null : KeyAt(entry.Stop, SlotOf(level, slotName)))
    {
        if (snapshotBeforeDestroy && level != InstanceType.Resource)
            throw new OrchestratorDomainException("Only a resource is snapshotted before it is destroyed.");

        Grace = GraceOf(grace);
        SnapshotBeforeDestroy = snapshotBeforeDestroy;
    }

    /// <summary>
    /// Takes away a placement a release's version no longer names, after its environment's entry gate and after what
    /// the release deploys there, so the new placements are deployed before the old ones go. Its own policy step asks
    /// decommission policy of its destroy.
    /// </summary>
    /// <param name="after">The release's deploy groups in the environment that nothing else there follows.</param>
    public static TeardownStepGroup Departing(
        DestinationStepGroup entry,
        InstanceType level,
        EntityRef instanceRef,
        string slotName,
        BlueprintToolType tool,
        EntityRef blueprintVersionRef,
        EntityRef? environmentVersionRef,
        EntityRef? specVersionRef,
        TimeSpan? grace,
        bool snapshotBeforeDestroy,
        IReadOnlyList<string>? after = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Exits)
            throw new OrchestratorDomainException("In a release, a teardown group must come after an environment's entry gate.");

        return new TeardownStepGroup(
            level, instanceRef, entry.EnvironmentRef, slotName, tool, blueprintVersionRef, environmentVersionRef,
            specVersionRef, grace, snapshotBeforeDestroy, after, entry);
    }

    public static string KeyAt(string stop, string slotName) => $"{stop}/{slotName}/teardown";

    /// <summary>How long it waits before planning the destroy; null for no wait.</summary>
    public TimeSpan? Grace { get; private set; }

    public bool SnapshotBeforeDestroy { get; private set; }

    public override string ChangingStep => Tool == BlueprintToolType.Helm ? Keys.Uninstall : Keys.Destroy;

    public override string ReadingStep => Keys.Decommission;

    private static TimeSpan? GraceOf(TimeSpan? grace) =>
        grace is { } wait && wait <= TimeSpan.Zero ? null : grace;

    private static string LabelOf(InstanceType level, string slotName) => level switch
    {
        InstanceType.Foundation => "Tear down the foundation",
        InstanceType.Slot => $"Tear down slot {SlotOf(level, slotName)}",
        _ => $"Tear down in slot {SlotOf(level, slotName)}"
    };

    private static IReadOnlyList<Step> StepsFor(BlueprintToolType tool, TimeSpan? grace)
    {
        List<(string Key, WorkflowStepType Type, string Label)> steps = grace is null
            ? []
            : [(Keys.Grace, WorkflowStepType.AwaitGrace, "Grace")];

        steps.AddRange(tool == BlueprintToolType.Helm
            ?
            [
                (Keys.Resolve, WorkflowStepType.ResolveConfiguration, "Resolve"),
                (Keys.Init, WorkflowStepType.Init, "Init"),
                (Keys.Diff, WorkflowStepType.Diff, "Diff"),
                (Keys.Policy, WorkflowStepType.EvaluatePolicy, "Policy"),
                (Keys.Uninstall, WorkflowStepType.Uninstall, "Uninstall"),
                (Keys.Decommission, WorkflowStepType.Decommission, "Decommission")
            ]
            :
            [
                (Keys.Resolve, WorkflowStepType.ResolveConfiguration, "Resolve"),
                (Keys.Init, WorkflowStepType.Init, "Init"),
                (Keys.Plan, WorkflowStepType.Plan, "Plan"),
                (Keys.Policy, WorkflowStepType.EvaluatePolicy, "Policy"),
                (Keys.Destroy, WorkflowStepType.Destroy, "Destroy"),
                (Keys.Decommission, WorkflowStepType.Decommission, "Decommission")
            ]);

        return Chain(steps);
    }
}
