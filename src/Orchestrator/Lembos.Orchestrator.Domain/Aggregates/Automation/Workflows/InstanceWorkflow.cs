using Lembos.Core.Automation;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Work at instances (ADR012): an <see cref="InstanceStepGroup"/> per instance, with steps that come from the tool,
/// and, where the work waits for its turn, a gate that queues it.
/// </summary>
/// <remarks>
/// <para>
/// The plan half and the change half of an instance step group run apart on the worker, with its policy step between
/// them, so every approval is given on the plan it agrees to (ADR006).
/// </para>
/// <para>
/// A gate only queues. Work a person asks for at an instance is refused while the instance is busy, so it waits for
/// nothing and has no gate. A release along a path has an entry gate per environment instead
/// (<see cref="DestinationStepGroup"/>).
/// </para>
/// </remarks>
public abstract class InstanceWorkflow : Workflow
{
    /// <summary>The keys of its gate and steps. The worker uses the same keys.</summary>
    public static class Keys
    {
        public const string Gate = "gate";
        public const string Queue = "queue";
        public const string Destination = "destination";
        public const string Grace = "grace";
        public const string Resolve = "resolve";
        public const string Init = "init";
        public const string Plan = "plan";
        public const string Render = "render";
        public const string Diff = "diff";
        public const string Policy = "policy";
        public const string Apply = "apply";
        public const string Outputs = "outputs";
        public const string Upgrade = "upgrade";
        public const string Status = "status";
        public const string Destroy = "destroy";
        public const string Uninstall = "uninstall";
        public const string Decommission = "decommission";
        public const string Exit = "exit";
        public const string Empty = "empty";
        public const string Drift = "drift";
    }

    // EF Core
    protected InstanceWorkflow() { }

    /// <param name="groups">Its instance step groups, and the drain groups that hold a slot while it empties.</param>
    /// <param name="queued">Whether it waits for its turn, in a gate every instance step group follows.</param>
    protected InstanceWorkflow(
        WorkflowType type,
        EntityRef subject,
        IReadOnlyList<StepGroup> groups,
        Guid? createdById,
        bool queued = false)
        : base(type, subject, Layout(groups, queued), createdById)
    {
    }

    /// <summary>
    /// The policies its work is judged by besides plan time (ADR006): pre-deploy before something is deployed,
    /// decommission before something is destroyed. A person's request is refused at once where one of them blocks. Each
    /// instance step group's policy step asks them again of its own plan.
    /// </summary>
    public abstract PolicyEvaluationPhase GatePhase { get; }

    public IReadOnlyList<InstanceStepGroup> InstanceStepGroups =>
        [.. Groups.OfType<InstanceStepGroup>().OrderBy(group => group.Order)];

    /// <summary>
    /// Whether it waits for its turn in a <see cref="Keys.Queue"/> step. Its gate passes when its turn comes.
    /// </summary>
    public bool IsQueued => FindGroup(Keys.Gate)?.FindStep(Keys.Queue) is not null;

    /// <summary>
    /// The group <paramref name="groupKey"/> when it works on an instance; null for other groups, such as the gate.
    /// </summary>
    public InstanceStepGroup? InstanceStepGroupOf(string groupKey) => FindGroup(groupKey) as InstanceStepGroup;

    /// <summary>
    /// The checkpoints a policy step asks (ADR006). An instance step group's policy step asks plan time and the phase
    /// of its work after its plan: pre-deploy, or decommission for a teardown. A release's entry gate asks promotion
    /// time. Empty for any other step.
    /// </summary>
    public IReadOnlyList<PolicyEvaluationPhase> PolicyCheckpointsOf(string groupKey, string stepKey) => (FindGroup(groupKey), stepKey) switch
    {
        (DestinationStepGroup, Keys.Policy) => [PolicyEvaluationPhase.PromotionTime],
        (TeardownStepGroup, Keys.Policy) => [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.DecommissionTime],
        (InstanceStepGroup, Keys.Policy) => [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.PreDeploy],
        _ => []
    };

    /// <summary>The entry and exit gates of a release's environments.</summary>
    public IReadOnlyList<DestinationStepGroup> DestinationStepGroups =>
        [.. Groups.OfType<DestinationStepGroup>().OrderBy(group => group.Order)];

    public IReadOnlyList<DestinationStepGroup> EntryGates =>
        [.. DestinationStepGroups.Where(group => !group.Exits)];

    /// <summary>The exit gate of the environment <paramref name="entry"/> enters; null where it has none.</summary>
    public DestinationStepGroup? ExitOf(DestinationStepGroup entry) =>
        DestinationStepGroups.FirstOrDefault(group => group.Exits && group.Key == DestinationStepGroup.ExitKeyOf(entry));

    /// <summary>The entry gate of the environment <paramref name="exit"/> leaves; null where it has none.</summary>
    public DestinationStepGroup? EntryOf(DestinationStepGroup exit) =>
        EntryGates.FirstOrDefault(group => DestinationStepGroup.ExitKeyOf(group) == exit.Key);

    /// <summary>Whether it is a release along a path, whose destination groups take the place of the gate.</summary>
    public bool WalksPath => Groups.Any(group => group is DestinationStepGroup);

    /// <summary>The entry gate <paramref name="group"/> follows; null where it follows none.</summary>
    public DestinationStepGroup? DestinationOf(StepGroup group) =>
        group.DependsOn.Select(FindGroup).OfType<DestinationStepGroup>().FirstOrDefault(gate => !gate.Exits);

    /// <summary>
    /// The instance step groups behind the entry gate <paramref name="destination"/>: its environment's deploys and
    /// teardowns.
    /// </summary>
    public IReadOnlyList<InstanceStepGroup> GroupsAt(DestinationStepGroup destination) =>
        [.. InstanceStepGroups.Where(group => group.DependsOn.Contains(destination.Key, StringComparer.Ordinal))];

    public IReadOnlyList<DrainStepGroup> DrainStepGroups =>
        [.. Groups.OfType<DrainStepGroup>().OrderBy(group => group.Order)];

    private static IReadOnlyList<StepGroup> Layout(IReadOnlyList<StepGroup> groups, bool queued)
    {
        ArgumentNullException.ThrowIfNull(groups);

        if (groups.Count == 0)
            throw new OrchestratorDomainException("A workflow at instances works on at least one instance.");

        if (groups.FirstOrDefault(group => group is not (InstanceStepGroup or DrainStepGroup or DestinationStepGroup)) is { } other)
            throw new OrchestratorDomainException($"A workflow at instances has no {other.Type} step group.");

        if (groups.Any(group => group is DestinationStepGroup))
        {
            if (queued || groups.Any(group => group is PreviewStepGroup))
                throw new OrchestratorDomainException("A release along a path cannot wait in a queue or only plan.");

            return groups;
        }

        var instances = groups.OfType<InstanceStepGroup>().ToList();
        var previews = instances.Count > 0 && instances[0] is PreviewStepGroup;

        if (instances.Any(group => group is PreviewStepGroup != previews))
            throw new OrchestratorDomainException("A workflow at instances either previews every instance or changes every instance.");

        if (!queued)
            return groups;

        if (previews || instances.Count == 0)
            throw new OrchestratorDomainException("Only work that changes an instance waits for its turn.");

        foreach (var instance in instances)
            instance.Follow(Keys.Gate);

        return [new GateStepGroup(Keys.Gate, "Wait for its turn", [new Step(Keys.Queue, WorkflowStepType.AwaitQueue, "Queue")]), .. groups];
    }
}
