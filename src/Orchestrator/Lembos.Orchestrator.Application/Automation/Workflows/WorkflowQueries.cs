using DispatchR.Abstractions.Send;
using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

// ── Reading it ──

/// <summary>One predefined step.</summary>
/// <param name="DependsOn">The steps of its group it waits for; none for one that can do its work at once.</param>
public sealed record StepDto(string Key, WorkflowStepType Type, string Label, IReadOnlyList<string> DependsOn);

/// <summary>One predefined group of steps, in its kind's shape (ADR012).</summary>
public abstract record StepGroupDto(
    StepGroupType Type,
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps)
{
    public static StepGroupDto From(StepGroup group)
    {
        IReadOnlyList<StepDto> steps =
        [
            .. group.Steps.Select(step => new StepDto(step.Key, step.Type, step.Label, step.DependsOn))
        ];

        return group switch
        {
            GateStepGroup => new GateStepGroupDto(group.Key, group.Label, group.Order, group.DependsOn, steps),
            CheckStepGroup => new CheckStepGroupDto(group.Key, group.Label, group.Order, group.DependsOn, steps),
            InspectStepGroup => new InspectStepGroupDto(group.Key, group.Label, group.Order, group.DependsOn, steps),
            ProvisionStepGroup provision => new ProvisionStepGroupDto(
                group.Key, group.Label, group.Order, group.DependsOn, steps, provision.Level, provision.RequireInstance().Id,
                provision.EnvironmentRef.Id, provision.SlotName, provision.Tool, provision.BlueprintVersionRef.Id,
                provision.EnvironmentVersionRef?.Id, provision.SpecVersionRef?.Id),
            PreviewStepGroup preview => new PreviewStepGroupDto(
                group.Key, group.Label, group.Order, group.DependsOn, steps, preview.Level, preview.RequireInstance().Id,
                preview.EnvironmentRef.Id, preview.SlotName, preview.Tool, preview.BlueprintVersionRef.Id,
                preview.EnvironmentVersionRef?.Id),
            ReleaseStepGroup release => new ReleaseStepGroupDto(
                group.Key, group.Label, group.Order, group.DependsOn, steps, release.Level, release.InstanceRef?.Id,
                release.EnvironmentRef.Id, release.SlotName, release.Tool, release.BlueprintVersionRef.Id,
                release.EnvironmentVersionRef?.Id, release.SpecVersionRef?.Id, release.ArtifactRef?.Id, release.RollbackTo?.Id),
            DrainStepGroup drain => new DrainStepGroupDto(
                group.Key, group.Label, group.Order, group.DependsOn, steps, drain.SlotRef.Id, drain.SlotName, drain.EndsSlot),
            DestinationStepGroup destination => new DestinationStepGroupDto(
                group.Key, group.Label, group.Order, group.DependsOn, steps, destination.NodeKey, destination.EnvironmentRef.Id,
                destination.IsProduction, destination.Leaves, destination.Exits),
            TeardownStepGroup teardown => new TeardownStepGroupDto(
                group.Key, group.Label, group.Order, group.DependsOn, steps, teardown.Level, teardown.RequireInstance().Id,
                teardown.EnvironmentRef.Id, teardown.SlotName, teardown.Tool, teardown.BlueprintVersionRef.Id,
                teardown.EnvironmentVersionRef?.Id, teardown.SpecVersionRef?.Id, teardown.Grace, teardown.SnapshotBeforeDestroy),
            DriftCheckStepGroup check => new DriftCheckStepGroupDto(
                group.Key, group.Label, group.Order, group.DependsOn, steps, check.Level, check.RequireInstance().Id,
                check.EnvironmentRef.Id, check.SlotName, check.Tool, check.BlueprintVersionRef.Id,
                check.EnvironmentVersionRef?.Id, check.SpecVersionRef?.Id),
            _ => throw new InvalidOperationException($"No read model for {Article.Before(group.Type)} step group.")
        };
    }
}

/// <summary>Steps that decide whether the work goes on at all, before any instance is touched.</summary>
public sealed record GateStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps)
    : StepGroupDto(StepGroupType.Gate, Key, Label, Order, DependsOn, Steps);

/// <summary>One thing a connection check asks.</summary>
public sealed record CheckStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps)
    : StepGroupDto(StepGroupType.Check, Key, Label, Order, DependsOn, Steps);

/// <summary>A reading of one level's source.</summary>
public sealed record InspectStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps)
    : StepGroupDto(StepGroupType.Inspect, Key, Label, Order, DependsOn, Steps);

/// <summary>Steps that work on one instance with one tool, fixed when its workflow was made (ADR012).</summary>
/// <param name="InstanceId">
/// The instance it applies or plans: a component's or resource's in a slot, the foundation, or a slot. Null for a
/// release's group whose destination has not been entered yet.
/// </param>
/// <param name="SlotName">The slot it is in; for a foundation, the slot whose targets and values it uses.</param>
public abstract record InstanceStepGroupDto(
    StepGroupType Type,
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    InstanceType InstanceType,
    Guid? InstanceId,
    Guid EnvironmentId,
    string SlotName,
    BlueprintToolType Tool,
    Guid BlueprintVersionId,
    Guid? EnvironmentVersionId,
    Guid? SpecVersionId)
    : StepGroupDto(Type, Key, Label, Order, DependsOn, Steps);

/// <summary>Builds a blueprint version at an instance that belongs to no component.</summary>
public sealed record ProvisionStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    InstanceType InstanceType,
    Guid? InstanceId,
    Guid EnvironmentId,
    string SlotName,
    BlueprintToolType Tool,
    Guid BlueprintVersionId,
    Guid? EnvironmentVersionId,
    Guid? SpecVersionId)
    : InstanceStepGroupDto(
        StepGroupType.Provision, Key, Label, Order, DependsOn, Steps, InstanceType, InstanceId, EnvironmentId, SlotName, Tool,
        BlueprintVersionId, EnvironmentVersionId, SpecVersionId);

/// <summary>Plans what a draft version would change at one built instance, and changes nothing.</summary>
/// <param name="EnvironmentVersionId">The draft version it previews; always set.</param>
public sealed record PreviewStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    InstanceType InstanceType,
    Guid? InstanceId,
    Guid EnvironmentId,
    string SlotName,
    BlueprintToolType Tool,
    Guid BlueprintVersionId,
    Guid? EnvironmentVersionId)
    : InstanceStepGroupDto(
        StepGroupType.Preview, Key, Label, Order, DependsOn, Steps, InstanceType, InstanceId, EnvironmentId, SlotName, Tool,
        BlueprintVersionId, EnvironmentVersionId, SpecVersionId: null);

/// <summary>
/// Deploys what a release ships at an instance: a component's build, or the earlier one a rollback returns to.
/// </summary>
/// <param name="ArtifactId">The build a component's group deploys; null for any other instance.</param>
/// <param name="RollbackToId">
/// For a rollback, what made the deployment it returns to: a group execution's id. Null otherwise.
/// </param>
public sealed record ReleaseStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    InstanceType InstanceType,
    Guid? InstanceId,
    Guid EnvironmentId,
    string SlotName,
    BlueprintToolType Tool,
    Guid BlueprintVersionId,
    Guid? EnvironmentVersionId,
    Guid? SpecVersionId,
    Guid? ArtifactId,
    Guid? RollbackToId)
    : InstanceStepGroupDto(
        StepGroupType.Release, Key, Label, Order, DependsOn, Steps, InstanceType, InstanceId, EnvironmentId, SlotName, Tool,
        BlueprintVersionId, EnvironmentVersionId, SpecVersionId);

/// <summary>Destroys what stands at one instance with its tool, and ends the instance.</summary>
/// <param name="Grace">How long it waits before planning the destroy; null for no wait.</param>
/// <param name="SnapshotBeforeDestroy">Whether the module is asked to snapshot what it destroys.</param>
public sealed record TeardownStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    InstanceType InstanceType,
    Guid? InstanceId,
    Guid EnvironmentId,
    string SlotName,
    BlueprintToolType Tool,
    Guid BlueprintVersionId,
    Guid? EnvironmentVersionId,
    Guid? SpecVersionId,
    TimeSpan? Grace,
    bool SnapshotBeforeDestroy)
    : InstanceStepGroupDto(
        StepGroupType.Teardown, Key, Label, Order, DependsOn, Steps, InstanceType, InstanceId, EnvironmentId, SlotName, Tool,
        BlueprintVersionId, EnvironmentVersionId, SpecVersionId);

/// <summary>
/// Asks the tool whether what stands at one component's or resource's instance is still what it left there, and changes
/// nothing. Its versions are those of the deployment it checks.
/// </summary>
public sealed record DriftCheckStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    InstanceType InstanceType,
    Guid? InstanceId,
    Guid EnvironmentId,
    string SlotName,
    BlueprintToolType Tool,
    Guid BlueprintVersionId,
    Guid? EnvironmentVersionId,
    Guid? SpecVersionId)
    : InstanceStepGroupDto(
        StepGroupType.DriftCheck, Key, Label, Order, DependsOn, Steps, InstanceType, InstanceId, EnvironmentId, SlotName, Tool,
        BlueprintVersionId, EnvironmentVersionId, SpecVersionId);

/// <summary>Waits for one slot to empty, holding it meanwhile.</summary>
/// <param name="EndsSlot">
/// Whether it also ends the slot once it is empty: a slot torn down with no level of its own.
/// </param>
public sealed record DrainStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    Guid SlotInstanceId,
    string SlotName,
    bool EndsSlot)
    : StepGroupDto(StepGroupType.Drain, Key, Label, Order, DependsOn, Steps);

/// <summary>
/// A gate of one environment that a release goes into. It is either the entry gate, whose steps must hold before the
/// release deploys there or takes placements away, or the exit gate, which passes once all of that has happened.
/// </summary>
/// <param name="NodeKey">
/// The node of the path whose environment it gates; null for an environment the version leaves.
/// </param>
/// <param name="Leaves">
/// Whether the version leaves the environment, so the release only takes placements away there.
/// </param>
/// <param name="Exits">Whether it is the environment's exit gate rather than its entry gate.</param>
public sealed record DestinationStepGroupDto(
    string Key,
    string Label,
    int Order,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<StepDto> Steps,
    string? NodeKey,
    Guid EnvironmentId,
    bool IsProduction,
    bool Leaves,
    bool Exits)
    : StepGroupDto(StepGroupType.Destination, Key, Label, Order, DependsOn, Steps);

/// <summary>One execution of a workflow.</summary>
/// <param name="Reason">Why it ended as it did, where that is more than its status says.</param>
public sealed record AttemptDto(
    int Sequence,
    AttemptStatus Status,
    DateTimeOffset CreatedAt,
    Guid? CreatedById,
    DateTimeOffset? EndedAt,
    string? Reason);

/// <summary>What one step did in one attempt.</summary>
/// <param name="Id">The id its transcript and its live output are stored and published under (ADR013).</param>
public sealed record StepExecutionDto(
    Guid Id,
    string StepKey,
    WorkflowStepType Type,
    StepStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Error,
    string? Reason,
    StepReportDto? Report,
    StepTranscriptDto? Transcript = null)
{
    /// <summary>
    /// Whether the person reading may agree here now for some policy. The answer for each policy is on its row of the
    /// report (<see cref="ApprovalOwedDto.CanApprove"/>).
    /// </summary>
    public bool CanApprove { get; init; }

    /// <summary>Whether the person reading may say no here now for some policy.</summary>
    public bool CanReject { get; init; }

    /// <summary>
    /// When a step whose worker went away is tried again, while it waits for that; null otherwise, and where the next
    /// try starts straight away.
    /// </summary>
    public DateTimeOffset? RetryAt { get; init; }
}

/// <summary>What one group did in one attempt.</summary>
/// <param name="Status">
/// The group's status, worked out by the server from its steps, so a client decides nothing.
/// </param>
/// <param name="ReachedAt">When every group before it had passed; null while it still waits for them.</param>
/// <param name="CancellationReason">Why a person asked it to stop, where somebody did.</param>
/// <param name="IsStopping">
/// Whether a person asked it to stop while a step ran, and the step has not stopped yet.
/// </param>
/// <param name="CanBeCancelled">
/// Whether a person may ask it to stop now: it works on an instance, has not ended, and no stop is already pending.
/// </param>
public sealed record GroupExecutionDto(
    Guid Id,
    string GroupKey,
    StepStatus Status,
    int Interruptions,
    DateTimeOffset? ReachedAt,
    DateTimeOffset? EndedAt,
    long ConcurrencyToken,
    IReadOnlyList<StepExecutionDto> Steps,
    string? CancellationReason = null,
    bool IsStopping = false,
    bool CanBeCancelled = false)
{
    /// <summary>When its first step started; null while none has.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>What it waits on, in the waiting step's words; null while no step waits.</summary>
    public string? WaitingOn { get; init; }

    /// <summary>
    /// What its plan or diff would change; null until it has planned, and for a group that never plans.
    /// </summary>
    public ChangeCountsDto? Changes { get; init; }

    /// <summary>
    /// The component or resource that a release's destination waits for to be built, while it waits for one; null
    /// otherwise. It is named as the waiting step's words name it, so a page can link it there.
    /// </summary>
    public AwaitedDependencyDto? AwaitsDependency { get; init; }

    /// <summary>
    /// What its tool brings under the state before it plans: the resources a person adopted when the attempt before
    /// found them standing outside it (ADR012). Empty for most work.
    /// </summary>
    public IReadOnlyList<ResourceImportDto> Imports { get; init; } = [];
}

/// <summary>
/// What to do about a resource an apply found standing outside its tool's state: the choice a retry would accept for it
/// (ADR012).
/// </summary>
/// <param name="GroupKey">The group whose apply found it.</param>
/// <param name="Address">Its address in the root module, as the tool named it.</param>
/// <param name="ExistingId">The ID the tool's error named for what stands there.</param>
/// <param name="Reason">Why it is neither adopted nor replaced; null when it may be.</param>
public sealed record NextStepDto(string GroupKey, string Address, string ExistingId, AdoptionChoice Choice, string? Reason);

/// <summary>A resource a group imports into its tool's state, by its address and the ID it is imported by.</summary>
/// <param name="Replace">Whether the plan also replaces it, destroying what stands and making it again.</param>
public sealed record ResourceImportDto(string Address, string Id, bool Replace = false);

/// <summary>A component or resource a release waits for, as a page links it.</summary>
/// <param name="Type">The entity type: <c>component</c> or <c>resource</c>.</param>
/// <param name="Name">Its qualified name: <c>ordering/order-api</c>.</param>
public sealed record AwaitedDependencyDto(string Type, Guid Id, string Name);

/// <summary>
/// What a piece of work plans to change: how many things it adds, changes and destroys (<see cref="ChangeCounts"/>).
/// </summary>
/// <param name="IsComplete">
/// Whether every plan that found changes counted them by kind. A chart's diff counts its objects only as changes.
/// </param>
public sealed record ChangeCountsDto(int Add, int Change, int Destroy, bool IsComplete)
{
    public static ChangeCountsDto? From(ChangeCounts? counts) =>
        counts is null ? null : new ChangeCountsDto(counts.Add, counts.Change, counts.Destroy, counts.IsComplete);
}

/// <summary>A step that waits, and what it waits on. A list of work shows it where the work does not move.</summary>
/// <param name="Reason">What it waits on, in the step's own words.</param>
/// <param name="Report">
/// What the step reports while it waits: how many approvals it has, how many placements still stand in a slot, what a
/// queue holds it behind.
/// </param>
public sealed record WaitingStepDto(
    string GroupKey, string StepKey, WorkflowStepType Type, string? Reason, StepReportDto? Report = null);

/// <summary>
/// Where a workflow's latest attempt failed: the first step that failed, in the order the groups are laid out.
/// </summary>
/// <param name="Label">The step's name, as its group lays it out.</param>
/// <param name="Error">Why it failed, in its own words.</param>
public sealed record FailedStepDto(string GroupKey, string StepKey, string Label, string? Error);

/// <summary>
/// A workflow drawn as a graph: a start node, a node per step group, an edge where a group waits for another, and the
/// boxes that hold nodes together. For a release, there is a box per stage, and each holds a box per environment
/// (ADR015).
/// </summary>
public sealed record WorkflowGraphDto(
    IReadOnlyList<WorkflowGraphNodeDto> Nodes,
    IReadOnlyList<WorkflowGraphEdgeDto> Edges,
    IReadOnlyList<WorkflowGraphBoxDto> Boxes);

/// <summary>One node: the start, or a step group under a short name.</summary>
/// <param name="GroupKey">The group it draws; null for the start node.</param>
/// <param name="BoxKey">The innermost box it sits in; null outside any.</param>
public sealed record WorkflowGraphNodeDto(string Key, string Label, string? GroupKey, string? BoxKey);

/// <summary>One edge: <paramref name="To"/> waits for <paramref name="From"/>.</summary>
public sealed record WorkflowGraphEdgeDto(string From, string To);

/// <summary>One box of nodes.</summary>
/// <param name="Title">
/// A stage box's stage as <c>EnvironmentStage</c> names it (<c>dev</c>, <c>test</c>, <c>staging</c>, <c>prod</c>), or
/// an environment box's environment.
/// </param>
/// <param name="Caption">
/// What else a box shows: <c>leaving</c> for an environment that the release only takes placements away from.
/// </param>
/// <param name="ParentKey">The box it sits in; null for a stage box.</param>
public sealed record WorkflowGraphBoxDto(string Key, string Title, string? Caption, string? ParentKey);

/// <summary>What one finished step found, in its type's shape.</summary>
public abstract record StepReportDto(WorkflowStepType Type);

public sealed record ProbeTargetReportDto(VerificationStatus Status, string? Message) : StepReportDto(WorkflowStepType.ProbeTarget);

public sealed record VerifyIdentityReportDto(VerificationStatus Status, string? Message, string? AuthenticatedAs)
    : StepReportDto(WorkflowStepType.VerifyIdentity);

public sealed record ProbeSourceAccessReportDto(VerificationStatus Status, string? Message)
    : StepReportDto(WorkflowStepType.ProbeSourceAccess);

public sealed record ReadDirectoryReportDto(VerificationStatus Status, string? Message)
    : StepReportDto(WorkflowStepType.ReadDirectory);

public sealed record FetchArtifactReportDto(BlueprintVersionAvailability Availability, string? Message, string? Digest)
    : StepReportDto(WorkflowStepType.FetchArtifact);

/// <param name="State">A <c>SourceInterfaceState</c>: <c>Read</c> or <c>Unreadable</c>.</param>
public sealed record ReadInterfaceReportDto(string State, string? Message, int Inputs, int Outputs, int Providers)
    : StepReportDto(WorkflowStepType.ReadInterface);

/// <summary>
/// How many of a reading's batches are stored, out of how many. While the step runs, it shows how far it got.
/// </summary>
public sealed record RecordInterfaceReportDto(int Recorded, int Batches) : StepReportDto(WorkflowStepType.RecordInterface);

/// <summary>What an import changed on the draft, or why it changed nothing.</summary>
public sealed record ImportInterfaceReportDto(bool Imported, string Message) : StepReportDto(WorkflowStepType.ImportInterface);

/// <summary>The configuration the group's first step worked out when the group started.</summary>
/// <param name="ExecutionTargetId">
/// The target the tool runs against; null for a module that uses no provider target and whose state the platform
/// stores.
/// </param>
public sealed record ResolveConfigurationReportDto(Guid? ExecutionTargetId, ToolContextModel ToolContext)
    : StepReportDto(WorkflowStepType.ResolveConfiguration);

/// <summary>The tool's workspace is ready.</summary>
public sealed record InitReportDto() : StepReportDto(WorkflowStepType.Init);

/// <summary>What applying the plan would change. The counts are null where the tool did not count.</summary>
/// <param name="Changes">
/// Each resource it would take an action on, sorted; null where the plan was not read resource by resource.
/// </param>
/// <param name="Omitted">
/// How many more resources it would take an action on than <paramref name="Changes"/> names.
/// </param>
public sealed record PlanReportDto(
    bool HasChanges,
    int? Add,
    int? Change,
    int? Destroy,
    IReadOnlyList<PlannedChangeDto>? Changes = null,
    int Omitted = 0) : StepReportDto(WorkflowStepType.Plan);

/// <summary>One thing on which a plan or a diff would take an action, and what that action is.</summary>
/// <param name="Address">A Terraform resource's address, or a Kubernetes object as <c>namespace/Kind/name</c>.</param>
/// <param name="Kubernetes">For a Kubernetes object, what names it: its API version, kind, namespace and name.</param>
public sealed record PlannedChangeDto(string Address, ChangeAction Action, KubernetesObjectDto? Kubernetes = null)
{
    public static IReadOnlyList<PlannedChangeDto>? From(IReadOnlyList<PlannedChange>? changes) =>
        changes is null
            ? null
            : [.. changes.Select(change => new PlannedChangeDto(change.Address, change.Action, KubernetesObjectDto.From(change.Kubernetes)))];
}

/// <summary>A Kubernetes object, as a chart renders it and a reader finds it in the cluster.</summary>
public sealed record KubernetesObjectDto(string? ApiVersion, string Kind, string? Namespace, string Name)
{
    public static KubernetesObjectDto? From(KubernetesObject? named) =>
        named is null ? null : new KubernetesObjectDto(named.ApiVersion, named.Kind, named.Namespace, named.Name);
}

/// <summary>The chart's manifest is rendered.</summary>
public sealed record RenderReportDto() : StepReportDto(WorkflowStepType.Render);

/// <summary>
/// What installing the rendered manifest would change. The count is null where the tool did not count.
/// </summary>
/// <param name="Changes">
/// Each object it would add, change or remove, sorted; null where the diff did not name them.
/// </param>
/// <param name="Omitted">How many more objects change than <paramref name="Changes"/> names.</param>
public sealed record DiffReportDto(
    bool HasChanges,
    int? ObjectsChanged,
    IReadOnlyList<PlannedChangeDto>? Changes = null,
    int Omitted = 0) : StepReportDto(WorkflowStepType.Diff);

/// <summary>The approved plan is applied: what it did to each resource the plan named.</summary>
/// <param name="Changes">Each resource, sorted, with how its change ended; null where the tool could not say.</param>
/// <param name="Omitted">
/// How many more resources the plan took an action on than <paramref name="Changes"/> names.
/// </param>
public sealed record ApplyReportDto(IReadOnlyList<AppliedChangeDto>? Changes = null, int Omitted = 0)
    : StepReportDto(WorkflowStepType.Apply);

/// <summary>
/// What an apply or a destroy did to one resource the plan named, and how long the tool took over it.
/// </summary>
/// <param name="Seconds">How long the tool took over it, where it said.</param>
/// <param name="Kubernetes">For a Kubernetes object, what names it.</param>
/// <param name="Error">What went wrong with it, where the tool tied an error to it.</param>
/// <param name="ExistingId">
/// The ID of what already stands at its address outside the tool's state, where the tool's error named one. A retry
/// of the workflow can adopt it (<c>retryWorkflow</c>'s <c>adopt</c>).
/// </param>
public sealed record AppliedChangeDto(
    string Address,
    ChangeAction Action,
    ChangeOutcome Outcome,
    int? Seconds,
    KubernetesObjectDto? Kubernetes = null,
    string? Error = null,
    string? ExistingId = null)
{
    public static IReadOnlyList<AppliedChangeDto>? From(IReadOnlyList<AppliedChange>? changes) =>
        changes is null
            ? null
            :
            [
                .. changes.Select(change => new AppliedChangeDto(
                    change.Address, change.Action, change.Outcome, change.Seconds, KubernetesObjectDto.From(change.Kubernetes),
                    change.Error, change.ExistingId))
            ];
}

/// <summary>
/// The release is installed or upgraded: each object the approved difference named, and how its change ended.
/// </summary>
/// <param name="Changes">Each object, sorted; null where the difference named none.</param>
/// <param name="Omitted">How many more objects changed than <paramref name="Changes"/> names.</param>
public sealed record UpgradeReportDto(IReadOnlyList<AppliedChangeDto>? Changes = null, int Omitted = 0)
    : StepReportDto(WorkflowStepType.Upgrade);

/// <summary>
/// What a drift check found: each resource changed or gone, and each still as the tool left it, sorted.
/// </summary>
/// <param name="Omitted">How many more were found than <paramref name="Drifted"/> names.</param>
/// <param name="UnchangedOmitted">How many more were found unchanged than <paramref name="Unchanged"/> names.</param>
public sealed record DriftReportDto(
    IReadOnlyList<DriftedResourceDto> Drifted,
    int Omitted,
    IReadOnlyList<UnchangedResourceDto> Unchanged,
    int UnchangedOmitted)
    : StepReportDto(WorkflowStepType.CheckDrift)
{
    public static DriftReportDto From(DriftReport report) =>
        new(
            [.. report.Drifted.Select(DriftedResourceDto.From)], report.Omitted,
            [.. (report.Unchanged ?? []).Select(UnchangedResourceDto.From)], report.UnchangedOmitted);
}

/// <summary>
/// One resource that a drift check found as the tool left it, with what it holds. It may differ only in what a rule of
/// the blueprint version leaves out, which is shown and not counted.
/// </summary>
/// <param name="Values">
/// What it holds, as one JSON object by attribute name; null where it was too long to keep.
/// </param>
/// <param name="Sensitive">
/// The attributes the tool marks sensitive, whose values are not in <paramref name="Values"/>.
/// </param>
/// <param name="Kubernetes">
/// For an object a chart's release installed, what names it; null for a Terraform resource.
/// </param>
/// <param name="Before">
/// What the tool left, the same way, where something a rule leaves out changed; null otherwise, or where it was too
/// long to keep.
/// </param>
/// <param name="LeftOut">What changed that a rule of the blueprint version leaves out; empty where nothing did.</param>
public sealed record UnchangedResourceDto(
    string Address,
    string? Values,
    IReadOnlyList<string> Sensitive,
    KubernetesObjectDto? Kubernetes,
    string? Before,
    IReadOnlyList<LeftOutChangeDto> LeftOut)
{
    public static UnchangedResourceDto From(UnchangedResource resource) =>
        new(resource.Address, resource.Values, resource.Sensitive ?? [], KubernetesObjectDto.From(resource.Kubernetes),
            resource.Before, LeftOutChangeDto.From(resource.LeftOut));
}

/// <summary>
/// A change a drift check found and did not count: a rule of the blueprint version leaves it out, as something other
/// than the tool is meant to change it, or its provider alone sets it.
/// </summary>
/// <param name="Path">What changed, as the rule names it: <c>desired_capacity</c>, <c>/spec/replicas</c>.</param>
/// <param name="Rule">What it applies to: <c>every aws_autoscaling_group</c>, <c>Deployment 'web'</c>.</param>
/// <param name="ReadOnly">
/// Whether it is left out because its provider alone sets it, so no apply would change it back; false where a rule of
/// the blueprint version leaves it out.
/// </param>
public sealed record LeftOutChangeDto(string Path, string Rule, bool ReadOnly)
{
    public static IReadOnlyList<LeftOutChangeDto> From(IReadOnlyList<LeftOutChange>? leftOut) =>
        [.. (leftOut ?? []).Select(change => new LeftOutChangeDto(change.Path, change.Rule, change.ReadOnly))];
}

/// <summary>One resource a drift check found changed outside Lembos, as the tool reported it.</summary>
/// <param name="Address">A Terraform resource's address, or a chart's object as <c>namespace/Kind/name</c>.</param>
/// <param name="Attributes">
/// The names of the attributes, or the paths of the fields, that are not what the tool left, sorted.
/// </param>
/// <param name="Before">
/// What the tool's state held, as one JSON object by name. For a resource, that is every attribute, or only the
/// attributes that changed where the whole was too long to keep. For a chart's object, it is the whole object as its
/// release applies it. Null where even that was too long, and for an extra object.
/// </param>
/// <param name="After">What was found now, the same way; null for one that is gone.</param>
/// <param name="Sensitive">The attributes the tool marks sensitive, whose values are in neither side.</param>
/// <param name="Kubernetes">
/// For an object a chart's release installed, what names it; null for a Terraform resource.
/// </param>
/// <param name="LeftOut">
/// What else changed that a rule of the blueprint version leaves out: shown in both sides, and not in
/// <paramref name="Attributes"/>.
/// </param>
/// <param name="ExistingId">
/// For a resource outside the tool's state, the ID the deployment recorded for it, which an adoption imports it by.
/// </param>
public sealed record DriftedResourceDto(
    string Address,
    DriftChange Change,
    IReadOnlyList<string> Attributes,
    string? Before,
    string? After,
    IReadOnlyList<string> Sensitive,
    KubernetesObjectDto? Kubernetes,
    IReadOnlyList<LeftOutChangeDto> LeftOut,
    string? ExistingId = null)
{
    public static DriftedResourceDto From(DriftedResource resource) =>
        new(resource.Address, resource.Change, resource.Attributes, resource.Before, resource.After, resource.Sensitive ?? [],
            KubernetesObjectDto.From(resource.Kubernetes), LeftOutChangeDto.From(resource.LeftOut), resource.ExistingId);
}

/// <summary>The grace before a destroy, and when it ends.</summary>
public sealed record AwaitGraceReportDto(DateTimeOffset NotBefore) : StepReportDto(WorkflowStepType.AwaitGrace);

/// <summary>A slot emptying: how many placements still stand there, and when it was meant to be empty.</summary>
public sealed record AwaitEmptyReportDto(DateTimeOffset? Deadline, int Standing) : StepReportDto(WorkflowStepType.AwaitEmpty);

/// <summary>
/// A provision's turn: how many provisions of its environment were made before it and have not finished, and how many
/// of the levels it builds other work holds. Both are zero once its turn has come. It also says whether it waited for
/// its turn at all.
/// </summary>
public sealed record AwaitQueueReportDto(int Ahead, int Busy, bool Waited) : StepReportDto(WorkflowStepType.AwaitQueue);

/// <summary>
/// A release's destination: how its queue treats releases of the same subject, and the release it waits behind or that
/// took it over. The step's reason says what else it waits for.
/// </summary>
public sealed record AwaitDestinationReportDto(ReleaseQueueDiscipline? Discipline, Guid? Behind, Guid? SupersededBy)
    : StepReportDto(WorkflowStepType.AwaitDestination);

/// <summary>
/// A release finished in an environment: how many slots it deployed to there, and how many placements it took away.
/// </summary>
public sealed record ExitDestinationReportDto(int Deployed, int TakenAway) : StepReportDto(WorkflowStepType.ExitDestination);

/// <summary>The approved destroy plan is applied: what it did to each resource the plan named.</summary>
/// <param name="Changes">Each resource, sorted, with how its change ended; null where the tool could not say.</param>
/// <param name="Omitted">
/// How many more resources the plan took an action on than <paramref name="Changes"/> names.
/// </param>
public sealed record DestroyReportDto(IReadOnlyList<AppliedChangeDto>? Changes = null, int Omitted = 0)
    : StepReportDto(WorkflowStepType.Destroy);

/// <summary>The release is uninstalled: each object it removed, and how its removal ended.</summary>
/// <param name="Changes">Each object, sorted; null where the difference named none.</param>
/// <param name="Omitted">How many more objects were removed than <paramref name="Changes"/> names.</param>
public sealed record UninstallReportDto(IReadOnlyList<AppliedChangeDto>? Changes = null, int Omitted = 0)
    : StepReportDto(WorkflowStepType.Uninstall);

/// <summary>The instance is ended, and how many versions of the state the platform kept for it were deleted.</summary>
public sealed record DecommissionReportDto(int StateVersionsDeleted) : StepReportDto(WorkflowStepType.Decommission);

/// <summary>
/// What a module published: the names of its outputs, and which are sensitive. The values are never here.
/// </summary>
public sealed record ReadOutputsReportDto(IReadOnlyList<string> OutputNames, IReadOnlyList<string> SensitiveNames)
    : StepReportDto(WorkflowStepType.ReadOutputs);

/// <summary>
/// What a release published, read from its level's output mappings: the names, and which are sensitive.
/// </summary>
public sealed record ReadStatusReportDto(IReadOnlyList<string> OutputNames, IReadOnlyList<string> SensitiveNames)
    : StepReportDto(WorkflowStepType.ReadStatus);

/// <summary>
/// One policy's approvals at a policy step: whose members it asks, how many have agreed and who, and what the person
/// reading may do for it. Each policy is agreed to on its own (ADR006).
/// </summary>
/// <param name="Scope">Whose members may agree: the group that owns the work, or it and the groups above it.</param>
public sealed record ApprovalOwedDto(
    Guid PolicyId,
    string PolicyName,
    ApproverScope Scope,
    int Required,
    int Collected,
    int Outstanding,
    IReadOnlyList<StepApprovalDto> Approvals)
{
    /// <summary>
    /// Whether the person reading may agree for this policy now: the step waits for it, nothing holds the release it
    /// belongs to, and they hold the approve permission, are in its scope, did not ask for the work and have not agreed
    /// for it already.
    /// </summary>
    public bool CanApprove { get; init; }

    /// <summary>
    /// Whether the person reading may say no for this policy now: the step waits, and they could agree for it.
    /// </summary>
    public bool CanReject { get; init; }

    /// <summary>
    /// Why the person reading may not agree for this policy, written for them, while the step waits. Null where they
    /// may, and where the step does not wait. Without it, a person who asked for the work would see no action they can
    /// take and no reason.
    /// </summary>
    public string? CannotApproveBecause { get; init; }
}

/// <summary>One person who agreed, for one policy, at a policy step.</summary>
public sealed record StepApprovalDto(Guid PolicyId, Guid ApprovedById, DateTimeOffset ApprovedAt, string? Comment);

/// <summary>
/// A policy that asked at a policy step and stopped gating work while the step waited: suspended or archived.
/// </summary>
/// <param name="Because">Read after the policy's name: "was suspended: under review".</param>
public sealed record ReleasedPolicyDto(Guid PolicyId, string PolicyName, string Because);

/// <summary>What a policy step asked people for and collected, policy by policy, and who said no.</summary>
/// <param name="Owed">The policies that still ask, each with who agreed.</param>
/// <param name="IsMet">
/// Whether every policy has everyone it asked for. The server works this out, so clients do not.
/// </param>
/// <param name="RejectedFor">The policy the person who said no refused for.</param>
/// <param name="Released">The policies that asked and no longer do, so nobody is asked to agree for them.</param>
public sealed record PolicyApprovalsDto(
    IReadOnlyList<ApprovalOwedDto> Owed,
    bool IsMet,
    Guid? RejectedById,
    string? RejectedBecause,
    Guid? RejectedFor,
    IReadOnlyList<ReleasedPolicyDto> Released)
{
    public static PolicyApprovalsDto? From(PolicyApprovals? approvals) => approvals is null
        ? null
        : new PolicyApprovalsDto(
            [
                .. approvals.Owed.Select(owed => new ApprovalOwedDto(
                    owed.PolicyId, owed.PolicyName, owed.Scope, owed.Required, owed.Collected, owed.Outstanding,
                    [
                        .. approvals.Approvals
                            .Where(given => given.PolicyId == owed.PolicyId)
                            .Select(given => new StepApprovalDto(given.PolicyId, given.ApprovedById, given.ApprovedAt, given.Comment))
                    ]))
            ],
            approvals.IsMet, approvals.RejectedById, approvals.RejectedBecause, approvals.RejectedFor,
            [.. (approvals.Released ?? []).Select(released =>
                new ReleasedPolicyDto(released.PolicyId, released.PolicyName, released.Because))]);
}

/// <summary>
/// The verdict of each policy that applies at a policy step's checkpoints, and the approvals they ask for.
/// </summary>
/// <param name="Blocks">
/// Whether any verdict would block the next step. The server works this out, so clients do not.
/// </param>
/// <param name="Checks">
/// The verdicts that check the work — that pass, warn, fail or block on what it is — leaving out those of a policy that
/// only asks people to agree, whose row is in <paramref name="Approvals"/>.
/// </param>
/// <param name="Asks">
/// What the verdicts ask people for, one requirement per policy, whether or not the step asked them. A preview's step
/// never asks, and still says what its update would ask.
/// </param>
/// <param name="Approvals">
/// Who has to agree, policy by policy, who did, and who said no; null where nobody was asked.
/// </param>
public sealed record EvaluatePolicyReportDto(
    IReadOnlyList<PolicyEvaluationPhase> Checkpoints,
    IReadOnlyList<PolicyEvaluationDto> Verdicts,
    IReadOnlyList<PolicyEvaluationDto> Checks,
    IReadOnlyList<ApprovalRequirementDto> Asks,
    bool Blocks,
    PolicyApprovalsDto? Approvals) : StepReportDto(WorkflowStepType.EvaluatePolicy);

/// <summary>What one policy asks: how many distinct people, and whose members they are.</summary>
public sealed record ApprovalRequirementDto(Guid PolicyId, string PolicyName, int Required, ApproverScope Scope);

/// <summary>A workflow as one attempt of it stands: its predefined groups and what each did in that attempt.</summary>
/// <param name="Status">Its latest attempt's status. The server works it out, so a client decides nothing.</param>
/// <param name="Attempt">Which attempt <paramref name="Executions"/> are of: the one asked for, or the latest.</param>
public abstract record WorkflowDto(
    Guid Id,
    WorkflowType Type,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions)
{
    /// <summary>
    /// What the work is called, as a list of work shows it: "Apply 1.4.0", "Preview of 1.5.0", "Drain eu-north", a
    /// release's name.
    /// </summary>
    public string Title { get; init; } = "";

    /// <summary>
    /// Who asked for the work, or published what made it, by name; null where the platform started it on its own.
    /// </summary>
    public ActorDto? StartedBy { get; init; }

    /// <summary>When its latest attempt ended; null while it runs.</summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>
    /// What the shown attempt plans to change, summed over its groups; null until something planned, and for work that
    /// never plans.
    /// </summary>
    public ChangeCountsDto? Changes { get; init; }

    /// <summary>
    /// The first step of the shown attempt that waits, in the order the groups are laid out; null where none does.
    /// </summary>
    public WaitingStepDto? WaitingOn { get; init; }

    /// <summary>The workflow as a graph to draw.</summary>
    public WorkflowGraphDto Graph { get; init; } = new([], [], []);

    /// <summary>
    /// The tag of the version it builds, previews or releases: an environment version's, or a spec version's. Null for
    /// work that carries no version, such as a drain.
    /// </summary>
    public string? VersionTag { get; init; }

    /// <summary>
    /// Whether a retry would be accepted now: work at instances whose latest attempt ended failed, rejected or
    /// cancelled, and, for a version's provision, whose version is still in force. A retry can still be refused where
    /// other work holds an instance, with its own message.
    /// </summary>
    public bool CanRetry { get; init; }

    /// <summary>
    /// What to do about each resource the latest attempt's applies found standing outside the tool's state, while the
    /// work can be retried (ADR012). Empty for any other attempt, and for work with nothing standing outside its state.
    /// </summary>
    [Obsolete("Read nextStep, whose resources list the same.")]
    public IReadOnlyList<NextStepDto> NextSteps { get; init; } = [];

    /// <summary>
    /// The one next step for this work after its latest attempt: what it is, what it does, why, and whether people must
    /// approve it (ADR012). Null while it runs, where nothing is left to do, and for any other attempt.
    /// </summary>
    public NextStepAdviceDto? NextStep { get; init; }

    /// <summary>
    /// Whether the work can be given up now: a release along a path that runs and has not reached production.
    /// </summary>
    public bool CanAbandon { get; init; }

    /// <summary>What a check or a reading found, once it has ended; null for other work, and while it runs.</summary>
    public WorkflowCheckReportDto? Answer { get; init; }

    /// <summary>Who gave a release up, when and why; null for any other work, and while nobody has.</summary>
    public AbandonmentDto? Abandoned { get; init; }
}

/// <summary>
/// A release a person gave up: its groups were cancelled with the reason, and it is never retried. It is shown as an
/// ending of its own, separate from a cancel, so a reader sees that it was given up on purpose, and why.
/// </summary>
/// <param name="By">Who gave it up; null where they cannot be read.</param>
public sealed record AbandonmentDto(DateTimeOffset At, ActorDto? By, string Reason);

/// <summary>
/// What a check or a reading found, in a few words: whether everything it looked at answered as it should, and what
/// that was, such as "Reachable", "Available", "Unauthorized: Git sources" or "Read: 4 inputs, 2 outputs". A check that
/// ran and found something wrong has still succeeded as work. So its answer, not its status, says how its subject
/// stands.
/// </summary>
/// <param name="Drifted">
/// True for a drift check that found that what stands changed outside Lembos. That is not all well, and not a failure
/// either: the check did its work, and what it found is drift (ADR005).
/// </param>
public sealed record WorkflowCheckReportDto(bool Passed, string Text, bool Drifted = false);

public sealed record CheckConnectionWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions)
    : WorkflowDto(Id, WorkflowType.CheckConnection, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>Builds a blueprint version at instances. Its subject is the environment or the resource.</summary>
/// <param name="BuildsVersionId">
/// The environment version a published version's provision builds; null for any other.
/// </param>
public sealed record ProvisionWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions,
    Guid? BuildsVersionId = null)
    : WorkflowDto(Id, WorkflowType.Provision, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>
/// A release workflow: a component's build or a resource's spec version along its path, a component's rollback, or the
/// version in force redeployed at one placement.
/// </summary>
/// <param name="SpecVersionId">The spec version it releases along its path; null where it follows no path.</param>
/// <param name="ReachedProductionAt">When it first deployed in a production environment; null until it has.</param>
/// <param name="WalksPath">Whether it is a release along a path, rather than work at one placement.</param>
/// <param name="Name">What a release along a path is called; null where it follows no path.</param>
/// <param name="ArtifactId">The build a component's release ships along its path; null otherwise.</param>
/// <param name="Redeploys">
/// Whether it redeploys the version in force at one placement. Its tool then also puts back what changed outside Lembos.
/// </param>
public sealed record ReleaseWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions,
    Guid? SpecVersionId = null,
    DateTimeOffset? ReachedProductionAt = null,
    bool WalksPath = false,
    string? Name = null,
    Guid? ArtifactId = null,
    bool Redeploys = false)
    : WorkflowDto(Id, WorkflowType.Release, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>
/// A teardown: it destroys what stands at a component's or a resource's placement, and ends the placement.
/// </summary>
/// <param name="Reason">Why it was asked for, in the words of whoever asked for it.</param>
public sealed record TeardownWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions,
    string Reason)
    : WorkflowDto(Id, WorkflowType.Teardown, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>
/// A slot's drain: it waits for the slot to empty and, unless the slot is kept, tears it down. Its subject is the
/// environment.
/// </summary>
/// <param name="KeepsSlot">
/// Whether the slot is kept once it is empty: nothing is destroyed and the slot is not ended.
/// </param>
public sealed record DrainWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions,
    string SlotName,
    bool KeepsSlot)
    : WorkflowDto(Id, WorkflowType.Drain, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>
/// What publishing a draft version would change at each built level of its environment, planned and changing nothing.
/// Its subject is the environment.
/// </summary>
/// <param name="DraftVersionId">The draft version it previews.</param>
public sealed record DraftVersionPreviewWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions,
    Guid DraftVersionId)
    : WorkflowDto(
        Id, WorkflowType.DraftVersionPreview, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>
/// A drift check: whether what stands at a component's or a resource's instance is still what its tool left there. Its
/// subject is the component or the resource.
/// </summary>
public sealed record DriftCheckWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions)
    : WorkflowDto(Id, WorkflowType.DriftCheck, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>An inspect of a draft level's Terraform module.</summary>
/// <param name="BlueprintVersionId">The version whose level it reads.</param>
/// <param name="Level">
/// An <c>EnvironmentLevel</c>: <c>Foundation</c> or <c>Slot</c>; null for a workload's version.
/// </param>
public sealed record InspectModuleWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions,
    Guid BlueprintVersionId,
    string? Level)
    : WorkflowDto(Id, WorkflowType.InspectModule, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>An inspect of a draft level's Helm chart.</summary>
/// <param name="BlueprintVersionId">The version whose level it reads.</param>
/// <param name="Level">
/// An <c>EnvironmentLevel</c>: <c>Foundation</c> or <c>Slot</c>; null for a workload's version.
/// </param>
public sealed record InspectChartWorkflowDto(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    AttemptStatus? Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StepGroupDto> Groups,
    IReadOnlyList<AttemptDto> Attempts,
    int Attempt,
    IReadOnlyList<GroupExecutionDto> Executions,
    Guid BlueprintVersionId,
    string? Level)
    : WorkflowDto(Id, WorkflowType.InspectChart, SubjectType, SubjectId, Status, CreatedAt, Groups, Attempts, Attempt, Executions);

/// <summary>
/// One attempt of a workflow, with its groups and what each did. A worker reads it to run the attempt, and to find the
/// execution each step reports to.
/// </summary>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record GetWorkflowAttemptQuery(Guid WorkflowId, int Attempt) : IQuery<GetWorkflowAttemptQuery, WorkflowDto?>;

internal sealed class GetWorkflowAttemptQueryHandler(IWorkflowReader workflows, WorkflowDetailReader details)
    : IRequestHandler<GetWorkflowAttemptQuery, ValueTask<WorkflowDto?>>
{
    public async ValueTask<WorkflowDto?> Handle(GetWorkflowAttemptQuery request, CancellationToken cancellationToken) =>
        await workflows.GetAsync(request.WorkflowId, cancellationToken) is { } workflow
            ? await details.ReadAsync(workflow, request.Attempt, cancellationToken)
            : null;
}

/// <summary>Whether a reading of a draft level was asked for that no inspect has been made for yet.</summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetSourceInterfaceInspectWaitingQuery(Guid SourceInterfaceId)
    : IQuery<GetSourceInterfaceInspectWaitingQuery, bool>;

internal sealed class GetSourceInterfaceInspectWaitingQueryHandler(ISourceInterfaceReader observations, IWorkflowReader workflows)
    : IRequestHandler<GetSourceInterfaceInspectWaitingQuery, ValueTask<bool>>
{
    public async ValueTask<bool> Handle(GetSourceInterfaceInspectWaitingQuery request, CancellationToken cancellationToken) =>
        await observations.GetByIdAsync(request.SourceInterfaceId, cancellationToken) is { ReadRequestedAt: not null } observation
        && Workflow.Waits(observation.ReadRequestedAt, await workflows.GetLatestAsync(observation.ToRef(), cancellationToken));
}

/// <summary>A drain workflow, at the attempt asked for or its latest; null for any other workflow.</summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record GetDrainWorkflowQuery(Guid Id, int? Attempt = null) : IQuery<GetDrainWorkflowQuery, WorkflowDto?>;

internal sealed class GetDrainWorkflowQueryHandler(IWorkflowReader workflows, WorkflowDetailReader details)
    : IRequestHandler<GetDrainWorkflowQuery, ValueTask<WorkflowDto?>>
{
    public async ValueTask<WorkflowDto?> Handle(GetDrainWorkflowQuery request, CancellationToken cancellationToken) =>
        await workflows.GetAsync(request.Id, cancellationToken) is DrainWorkflow drain
            ? await details.ReadAsync(drain, request.Attempt, cancellationToken)
            : null;
}

/// <summary>Maps the aggregates to what is read of them. The statuses are the aggregates' own.</summary>
internal static class WorkflowMapping
{
    public static async ValueTask<WorkflowDto?> LatestCheckAsync(
        EntityRef subject,
        IWorkflowReader workflows,
        WorkflowDetailReader details,
        CancellationToken ct) =>
        await workflows.GetLatestAsync(WorkflowType.CheckConnection, subject, ct) is { } check
            ? await details.ReadAsync(check, attempt: null, ct)
            : null;

    /// <summary>
    /// Whether a request waits for a check to be made. The latest check is read only when there is a request.
    /// </summary>
    public static async ValueTask<bool> CheckWaitsAsync(
        EntityRef subject,
        DateTimeOffset? requestedAt,
        IWorkflowReader workflows,
        CancellationToken ct) =>
        requestedAt is not null
        && Workflow.Waits(requestedAt, await workflows.GetLatestAsync(WorkflowType.CheckConnection, subject, ct));

    /// <summary>One attempt of a workflow, read from what its groups did in it.</summary>
    public static WorkflowDto ToDto(Workflow workflow, int shown, IReadOnlyList<GroupExecution> ran)
    {
        var order = workflow.Groups.ToDictionary(group => group.Key, group => group.Order);

        // A group's steps are read in the order its workflow laid them out: the executions have no order of their own.
        IReadOnlyList<GroupExecutionDto> executed =
        [
            .. ran.OrderBy(execution => order.GetValueOrDefault(execution.GroupKey, int.MaxValue))
                .Select(execution => ToDto(execution, workflow.FindGroup(execution.GroupKey)))
        ];

        IReadOnlyList<StepGroupDto> groups = [.. workflow.Groups.OrderBy(group => group.Order).Select(StepGroupDto.From)];

        IReadOnlyList<AttemptDto> attempts =
        [
            .. workflow.Attempts.OrderBy(each => each.Sequence).Select(each => new AttemptDto(
                each.Sequence, each.Status, each.CreatedAt, each.CreatedById, each.EndedAt, each.Reason))
        ];

        return workflow switch
        {
            CheckConnectionWorkflow => new CheckConnectionWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed),
            InspectModuleWorkflow module => new InspectModuleWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed, module.BlueprintVersionId, module.Level?.ToString()),
            InspectChartWorkflow chart => new InspectChartWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed, chart.BlueprintVersionId, chart.Level?.ToString()),
            ProvisionWorkflow provision => new ProvisionWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed, provision.BuildsVersion?.Id),
            DraftVersionPreviewWorkflow preview => new DraftVersionPreviewWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed, preview.DraftVersionRef.Id),
            ReleaseWorkflow release => new ReleaseWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed, release.SpecVersionRef?.Id, release.ReachedProductionAt, release.WalksPath,
                release.Name, release.ArtifactRef?.Id, release.Redeploys),
            DrainWorkflow drain => new DrainWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed, drain.Drain.SlotName, drain.KeepsSlot),
            TeardownWorkflow teardown => new TeardownWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed, teardown.Reason),
            DriftCheckWorkflow => new DriftCheckWorkflowDto(
                workflow.Id, workflow.Subject.Type, workflow.Subject.Id, workflow.LatestAttempt?.Status, workflow.CreatedAt,
                groups, attempts, shown, executed),
            _ => throw new InvalidOperationException($"No read model for {Article.Before(workflow.Type)} workflow.")
        };
    }

    private static GroupExecutionDto ToDto(GroupExecution execution, StepGroup? group)
    {
        var steps = execution.Steps
            .OrderBy(step => group?.Steps.ToList().FindIndex(defined => defined.Key == step.StepKey) ?? 0)
            .ToList();

        return new GroupExecutionDto(
            execution.Id, execution.GroupKey, execution.Status, execution.Interruptions, execution.ReachedAt, execution.EndedAt,
            execution.ConcurrencyToken,
            [
                .. steps
                    .Select(step => new StepExecutionDto(
                    step.Id, step.StepKey, step.Type, step.Status, step.StartedAt, step.CompletedAt, step.Error, step.Reason,
                    ToDto(step.Report),
                    step.Transcript is { } seal
                        ? new StepTranscriptDto(
                            seal.Bytes, seal.Lines, seal.Digest, step.TranscriptRemovedAt, step.TranscriptRemovalPolicy,
                            step.TranscriptHead, step.TranscriptTail, step.TranscriptOmittedLines)
                        : null)
                    {
                        RetryAt = step.RetryAt
                    })
            ],
            execution.CancellationReason,
            IsStopping: execution.CancelRequestedAt is not null && !execution.IsEnded,
            CanBeCancelled: group is InstanceStepGroup or DrainStepGroup && !execution.IsEnded && execution.CancelRequestedAt is null)
        {
            StartedAt = steps.Min(step => step.StartedAt),
            WaitingOn = steps.FirstOrDefault(step => step.Status == StepStatus.Waiting)?.Reason,
            Changes = ChangeCountsDto.From(ChangeCounts.Of(steps)),
            Imports = [.. execution.Imports.Select(import => new ResourceImportDto(import.Address, import.Id, import.Replace))]
        };
    }

    internal static StepReportDto? ToDto(StepReport? report) => report switch
    {
        null => null,
        ProbeTargetReport probed => new ProbeTargetReportDto(probed.Status, probed.Message),
        VerifyIdentityReport verified => new VerifyIdentityReportDto(verified.Status, verified.Message, verified.AuthenticatedAs),
        ProbeSourceAccessReport access => new ProbeSourceAccessReportDto(access.Status, access.Message),
        ReadDirectoryReport directory => new ReadDirectoryReportDto(directory.Status, directory.Message),
        FetchArtifactReport fetched => new FetchArtifactReportDto(fetched.Availability, fetched.Message, fetched.Digest),
        ReadInterfaceReport read => new ReadInterfaceReportDto(read.State.ToString(), read.Message, read.Inputs, read.Outputs, read.Providers),
        RecordInterfaceReport recorded => new RecordInterfaceReportDto(recorded.Recorded, recorded.Batches),
        ImportInterfaceReport imported => new ImportInterfaceReportDto(imported.Imported, imported.Message),
        ResolveConfigurationReport resolved => new ResolveConfigurationReportDto(
            resolved.ExecutionTargetRef?.Id, ToolContextModel.From(resolved.ToolContext)),
        InitReport => new InitReportDto(),
        PlanReport plan => new PlanReportDto(
            plan.HasChanges, plan.Add, plan.Change, plan.Destroy, PlannedChangeDto.From(plan.Changes), plan.Omitted),
        EvaluatePolicyReport policy => new EvaluatePolicyReportDto(
            policy.Checkpoints,
            [.. policy.Verdicts.Select(PolicyEvaluationDto.From)],
            [.. policy.Checks.Select(PolicyEvaluationDto.From)],
            [.. policy.Asks.Select(asked => new ApprovalRequirementDto(asked.PolicyId, asked.PolicyName, asked.Required, asked.Scope))],
            policy.Blocks,
            PolicyApprovalsDto.From(policy.Approvals)),
        RenderReport => new RenderReportDto(),
        DiffReport diff => new DiffReportDto(
            diff.HasChanges, diff.ObjectsChanged, PlannedChangeDto.From(diff.Changes), diff.Omitted),
        ApplyReport apply => new ApplyReportDto(AppliedChangeDto.From(apply.Changes), apply.Omitted),
        UpgradeReport upgrade => new UpgradeReportDto(AppliedChangeDto.From(upgrade.Changes), upgrade.Omitted),
        DriftReport drift => DriftReportDto.From(drift),
        AwaitGraceReport grace => new AwaitGraceReportDto(grace.NotBefore),
        DestroyReport destroy => new DestroyReportDto(AppliedChangeDto.From(destroy.Changes), destroy.Omitted),
        UninstallReport uninstall => new UninstallReportDto(AppliedChangeDto.From(uninstall.Changes), uninstall.Omitted),
        DecommissionReport decommission => new DecommissionReportDto(decommission.StateVersionsDeleted),
        AwaitEmptyReport empty => new AwaitEmptyReportDto(empty.Deadline, empty.Standing),
        AwaitQueueReport queue => new AwaitQueueReportDto(queue.Ahead, queue.Busy, queue.Waited),
        AwaitDestinationReport destination => new AwaitDestinationReportDto(destination.Discipline, destination.Behind, destination.SupersededBy),
        ExitDestinationReport exit => new ExitDestinationReportDto(exit.Deployed, exit.TakenAway),
        ReadOutputsReport outputs => new ReadOutputsReportDto(outputs.OutputNames, outputs.SensitiveNames),
        ReadStatusReport status => new ReadStatusReportDto(status.OutputNames, status.SensitiveNames),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(report.Type)} report.")
    };
}
