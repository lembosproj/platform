using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

// ── Asking ──

/// <summary>
/// Asks whether what stands at a component's or a resource's instance is still what its tool left there (ADR005). This
/// is a drift check, and it changes nothing. It works out what stands, prepares the tool's workspace and asks the tool
/// what changed outside it. What it finds is recorded on the instance.
/// </summary>
/// <remarks>
/// Refused while other work holds the instance, as any work a person asks for is. Also refused where nothing stands to
/// check (<see cref="DriftCheckWorkflow.RefusalAt"/>).
/// </remarks>
/// <param name="InstanceId">The placement: a component's or a resource's workload instance.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record RequestDriftCheckCommand(Guid InstanceId) : ICommand<RequestDriftCheckCommand>;

internal sealed class RequestDriftCheckCommandHandler(
    IWorkloadInstanceReader workloadInstances,
    IComponentReader components,
    IResourceReader resources,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RequestDriftCheckCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RequestDriftCheckCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var instance = await workloadInstances.GetAsync(request.InstanceId, cancellationToken)
            ?? throw new NotFoundException("WorkloadInstance", request.InstanceId);

        var (ownerId, name) = await DriftChecks.SubjectOfAsync(instance, components, resources, cancellationToken);
        await ownership.EnsureReachesAsync(ownerId, name, cancellationToken);

        var check = await DriftChecks.StartAsync(instance, name, starter, actorId, cancellationToken);
        return check.Id;
    }
}

/// <summary>How a drift check is started. It is the same whoever asks: a person or the sweep.</summary>
internal static class DriftChecks
{
    /// <summary>
    /// Starts a drift check of what stands at <paramref name="instance"/>: the versions and tool it was built with.
    /// Refused where nothing stands, or other work holds it.
    /// </summary>
    /// <param name="name">The subject's name, as a refusal shows it.</param>
    public static async ValueTask<DriftCheckWorkflow> StartAsync(
        WorkloadInstance instance, string name, InstanceWorkflowStarter starter, Guid actorId, CancellationToken ct)
    {
        var where = $"'{name}' in slot '{instance.SlotName}'";

        if (DriftCheckWorkflow.RefusalAt(instance, $"at {where}") is { } refusal)
            throw new OrchestratorDomainException(refusal);

        var standing = instance.Deployment!;
        var group = new DriftCheckStepGroup(
            instance.Type, instance.ToRef(), instance.EnvironmentRef, instance.SlotName, standing.ToolType,
            standing.BlueprintVersionRef, standing.EnvironmentVersionRef ?? instance.Desired.EnvironmentVersionRef,
            standing.SpecVersionRef ?? instance.Desired.InstanceSpecVersionRef);

        return await starter.MakeQuestionAsync(
            DriftCheckWorkflow.For(instance.SubjectRef, group, actorId), _ => where, actorId, ct);
    }

    /// <summary>The group that owns the placement's component or resource, and its name.</summary>
    public static async ValueTask<(Guid OwnerId, string Name)> SubjectOfAsync(
        WorkloadInstance instance, IComponentReader components, IResourceReader resources, CancellationToken ct) =>
        instance.Type switch
        {
            InstanceType.Component => await components.GetAsync(instance.SubjectRef.Id, ct) is { } component
                ? (component.OwnerId, component.Name.ToString())
                : throw new NotFoundException("Component", instance.SubjectRef.Id),
            _ => await resources.GetAsync(instance.SubjectRef.Id, ct) is { } resource
                ? (resource.OwnerId, resource.Name.ToString())
                : throw new NotFoundException("Resource", instance.SubjectRef.Id)
        };
}

// ── The sweep ──

/// <summary>
/// How old a placement's latest drift check may be before the sweep checks it again (ADR005). It is the platform's
/// <c>drift:interval</c>. Zero means nothing is checked on a schedule.
/// </summary>
public sealed record DriftCheckInterval(TimeSpan Every)
{
    public static readonly DriftCheckInterval Off = new(TimeSpan.Zero);
}

/// <summary>A placement where a scheduled drift check is due.</summary>
/// <param name="LastCheckedAt">When its latest drift check was made. Null where none has been made.</param>
public sealed record DriftCheckDueDto(Guid InstanceId, DateTimeOffset? LastCheckedAt);

/// <summary>
/// The live placements where a scheduled drift check is due (ADR005). Something stands there, no other work holds them,
/// and their latest check is older than the interval. Placements never checked come first, then the ones unchecked for
/// longest. The Worker's drift sweep starts a check at each of them. Empty where the sweep is off.
/// </summary>
[RequiresPermission(InternalPermissionNames.Reconciliation.Observe)]
public sealed record ListDriftChecksDueQuery(int Take = Paging.DefaultPageSize)
    : IQuery<ListDriftChecksDueQuery, IReadOnlyList<DriftCheckDueDto>>;

internal sealed class ListDriftChecksDueQueryHandler(
    IWorkloadInstanceReader instances,
    IGroupExecutionReader executions,
    DriftCheckInterval interval,
    TimeProvider clock) : IRequestHandler<ListDriftChecksDueQuery, ValueTask<IReadOnlyList<DriftCheckDueDto>>>
{
    public async ValueTask<IReadOnlyList<DriftCheckDueDto>> Handle(ListDriftChecksDueQuery request, CancellationToken cancellationToken)
    {
        if (interval.Every <= TimeSpan.Zero)
            return [];

        List<DriftCheckDueDto> due = [];

        // One held by other work is passed over, not listed: the sweep would ask for a check it is refused, and a page
        // of those would read as nothing left to do.
        foreach (var instance in await instances.GetDueForDriftCheckAsync(clock.GetUtcNow(), interval.Every, cancellationToken))
        {
            if (due.Count >= request.Take)
                break;

            if (await executions.FindHolderAsync(instance.Id, cancellationToken) is null)
                due.Add(new DriftCheckDueDto(instance.Id, instance.DriftFinding?.CheckedAt));
        }

        return due;
    }
}

/// <summary>
/// Starts a drift check at a placement the sweep found due (ADR005). The check is made as the caller, the platform's
/// Drift Reconciler. It is the same check a person asks for, listed with its subject. Returns the check. Returns
/// nothing where the placement is no longer due (it was checked since, or nothing stands) or other work holds it now,
/// so asking again never starts a second check.
/// </summary>
[RequiresPermission(InternalPermissionNames.Reconciliation.Observe)]
public sealed record StartDueDriftCheckCommand(Guid InstanceId) : ICommand<StartDueDriftCheckCommand, Guid?>;

internal sealed class StartDueDriftCheckCommandHandler(
    IWorkloadInstanceReader workloadInstances,
    IComponentReader components,
    IResourceReader resources,
    InstanceWorkflowStarter starter,
    DriftCheckInterval interval,
    TimeProvider clock,
    ICurrentPrincipal principal) : IRequestHandler<StartDueDriftCheckCommand, ValueTask<Guid?>>
{
    public async ValueTask<Guid?> Handle(StartDueDriftCheckCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var instance = await workloadInstances.GetAsync(request.InstanceId, cancellationToken)
            ?? throw new NotFoundException("WorkloadInstance", request.InstanceId);

        if (!instance.DriftCheckDue(clock.GetUtcNow(), interval.Every)
            || await starter.RefusalAtAsync(instance.Id, "here", cancellationToken) is not null)
        {
            return null;
        }

        var (_, name) = await DriftChecks.SubjectOfAsync(instance, components, resources, cancellationToken);
        var check = await DriftChecks.StartAsync(instance, name, starter, actorId, cancellationToken);
        return check.Id;
    }
}

// ── What the worker records ──

/// <summary>
/// Records what a drift check's tool found changed outside Lembos (ADR005), and keeps it on the instance as its latest
/// finding. The instance reads as drifted while that finding describes what stands.
/// </summary>
/// <remarks>
/// A tool compares only what its state records, so it cannot say that the state lost a resource. The Orchestrator adds
/// those: what the deployment left in place, and the check did not read (<see cref="ResourcesOutsideState"/>).
/// </remarks>
/// <param name="Drifted">
/// Each resource found changed or gone, by its address. At most <see cref="PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="Omitted">How many more were found than <paramref name="Drifted"/> names.</param>
/// <param name="Output">What the step printed; see <see cref="CompleteWorkflowStepCommand.Output"/>.</param>
/// <param name="Unchanged">
/// Each resource found as the tool left it. At most <see cref="PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="UnchangedOmitted">How many more were found unchanged than <paramref name="Unchanged"/> names.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record RecordDriftCommand(
    Guid GroupExecutionId,
    string StepKey,
    IReadOnlyList<DriftedResourceInput> Drifted,
    int Omitted = 0,
    string? Output = null,
    IReadOnlyList<UnchangedResourceInput>? Unchanged = null,
    int UnchangedOmitted = 0) : ICommand<RecordDriftCommand>;

/// <summary>One resource a drift check found as the tool left it, apart from what a rule leaves out.</summary>
/// <param name="Values">
/// What it holds, as one JSON object by attribute name. Left out where it is longer than
/// <see cref="PlannedChangeList.MaxValues"/>.
/// </param>
/// <param name="Sensitive">
/// The attributes the tool marks sensitive, whose values are not in <paramref name="Values"/>.
/// </param>
/// <param name="Kubernetes">For an object a chart's release installed, what names it.</param>
/// <param name="Before">
/// What the tool left, in the same form, where something that a rule leaves out changed. None otherwise.
/// </param>
/// <param name="LeftOut">What changed that a rule of the blueprint version leaves out.</param>
public sealed record UnchangedResourceInput(
    string Address,
    string? Values = null,
    IReadOnlyList<string>? Sensitive = null,
    KubernetesObjectInput? Kubernetes = null,
    string? Before = null,
    IReadOnlyList<LeftOutChangeInput>? LeftOut = null);

/// <summary>
/// A change a drift check found and did not count: a rule of the blueprint version leaves it out, or it is read only.
/// </summary>
/// <param name="Path">What changed, as the rule names it: <c>desired_capacity</c>, <c>/spec/replicas</c>.</param>
/// <param name="Rule">What it applies to: <c>every aws_autoscaling_group</c>, <c>Deployment 'web'</c>.</param>
/// <param name="ReadOnly">Whether the provider alone sets it, so no apply would change it back.</param>
public sealed record LeftOutChangeInput(string Path, string Rule, bool ReadOnly = false);

/// <summary>One resource a drift check found changed outside Lembos, as the tool reported it.</summary>
/// <param name="Attributes">The names of the attributes that are not what the tool left.</param>
/// <param name="Before">
/// What the tool's state held, as one JSON object by name: every attribute of the resource, or only those that changed
/// where the whole would be too long. Left out where it is longer than <see cref="PlannedChangeList.MaxValues"/>.
/// </param>
/// <param name="After">What was found now, in the same form. None for a resource that is gone.</param>
/// <param name="Sensitive">The attributes the tool marks sensitive, whose values are in neither side.</param>
/// <param name="Kubernetes">For an object a chart's release installed, what names it.</param>
/// <param name="LeftOut">
/// What else changed that a rule of the blueprint version leaves out, shown in both sides.
/// </param>
public sealed record DriftedResourceInput(
    string Address,
    [property: AcceptedValues(typeof(DriftChange))] string Change,
    IReadOnlyList<string>? Attributes = null,
    string? Before = null,
    string? After = null,
    IReadOnlyList<string>? Sensitive = null,
    KubernetesObjectInput? Kubernetes = null,
    IReadOnlyList<LeftOutChangeInput>? LeftOut = null);

internal sealed class RecordDriftCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IWorkloadInstanceRepository workloadInstances,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<RecordDriftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordDriftCommand request, CancellationToken cancellationToken)
    {
        var (execution, _, group) = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);

        if (group is not DriftCheckStepGroup check)
            throw new OrchestratorDomainException($"Group '{execution.GroupKey}' is not a drift check.");

        var step = execution.FindStep(request.StepKey)!;
        var instance = await workloadInstances.GetAsync(check.RequireInstance().Id, cancellationToken);
        var lost = await ResourcesOutsideState.LostSinceDeploymentAsync(instance, request, executions, cancellationToken);
        var report = new DriftReport(
            [
                .. request.Drifted
                    .Select(resource => new DriftedResource(
                        resource.Address,
                        RequestMapping.ToEnum<DriftChange>(resource.Change, "change"),
                        [.. (resource.Attributes ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                        resource.Before,
                        resource.After,
                        [.. (resource.Sensitive ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                        ObjectOf(resource.Kubernetes),
                        LeftOutOf(resource.LeftOut)))
                    .Concat(lost)
                    .OrderBy(resource => resource.Address, StringComparer.Ordinal)
            ],
            request.Omitted,
            [
                .. (request.Unchanged ?? [])
                    .Select(resource => new UnchangedResource(
                        resource.Address, resource.Values,
                        [.. (resource.Sensitive ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                        ObjectOf(resource.Kubernetes),
                        resource.Before,
                        LeftOutOf(resource.LeftOut)))
                    .OrderBy(resource => resource.Address, StringComparer.Ordinal)
            ],
            request.UnchangedOmitted);

        if (step.Status == StepStatus.Succeeded && step.Report == report)
            return execution.Id;

        await transcripts.SealAsync(execution, step, request.Output, principal.PrincipalId, cancellationToken);
        execution.CompleteStep(request.StepKey, report, principal.PrincipalId);

        if (instance is { Deployment: { } standing })
        {
            instance.RecordDriftCheck(
                new DriftFinding(
                    standing.MadeBy, EntityRef.To(AutomationEntityTypes.GroupExecution, execution.Id), DateTimeOffset.UtcNow,
                    report.Count, report.Fingerprint),
                principal.PrincipalId);
            workloadInstances.Update(instance);
        }

        return execution.Id;
    }

    private static KubernetesObject? ObjectOf(KubernetesObjectInput? named) =>
        named is null ? null : new KubernetesObject(named.ApiVersion, named.Kind, named.Namespace, named.Name);

    /// <summary>What a rule left out, in path order, so a check that found it again records the same report.</summary>
    private static IReadOnlyList<LeftOutChange>? LeftOutOf(IReadOnlyList<LeftOutChangeInput>? leftOut) =>
        leftOut is null or { Count: 0 }
            ? null
            : [.. leftOut.Select(change => new LeftOutChange(change.Path, change.Rule, change.ReadOnly)).Distinct().OrderBy(change => change.Path, StringComparer.Ordinal)];
}
