using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// Redeploys the spec version in force at one placement: a release workflow that plans and applies the same version,
/// and for a component the same build (ADR012). It makes no new version. It puts back what changed outside Lembos, and
/// makes again what was deleted or torn down.
/// </summary>
/// <remarks>
/// <para>Returns the release workflow's id.</para>
/// <para>
/// It is an apply like any other: its plan meets before-deploy policy and approval, the slot must take rollouts, and
/// the placement must be free. It is refused while releases into the environment are frozen or suspended, and where the
/// version in force has not been released here yet: only its release takes it along the release path.
/// </para>
/// </remarks>
/// <param name="InstanceId">The component's or the resource's placement in one slot.</param>
/// <param name="Adopt">
/// Resources the placement's latest drift check found outside its tool's state, by address, to adopt: the run imports
/// each by the ID the check found, and its plan shows the import for approval.
/// </param>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record RedeployInstanceCommand(Guid InstanceId, IReadOnlyList<string>? Adopt = null) : ICommand<RedeployInstanceCommand>;

internal sealed class RedeployInstanceCommandHandler(
    RedeployCheck check,
    IInstanceSpecRepository specs,
    IResourceRepository resources,
    ISoftwareSystemRepository systems,
    IPlacementRuleRepository rules,
    IComponentRepository components,
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository environmentInstances,
    IWorkloadInstanceRepository workloadInstances,
    IArtifactRepository artifacts,
    IBlueprintRepository blueprints,
    IExecutionTargetRepository targets,
    IGroupExecutionReader executions,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RedeployInstanceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RedeployInstanceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var instance = await workloadInstances.GetAsync(request.InstanceId, cancellationToken)
            ?? throw new NotFoundException("WorkloadInstance", request.InstanceId);

        if (instance.Type == InstanceType.Component)
            await SubjectReachCheck.EnsureReachesComponentAsync(components, ownership, instance.SubjectRef.Id, cancellationToken);
        else
            await SubjectReachCheck.EnsureReachesResourceAsync(resources, ownership, instance.SubjectRef.Id, cancellationToken);

        var (refusal, run) = await check.CheckAsync(instance, cancellationToken);

        if (run is null)
            throw new OrchestratorDomainException(refusal!);

        // Read before the placement changes: the finding is about the deployment that stands now.
        var imports = await ImportsAsync(instance, request.Adopt ?? [], cancellationToken);
        var build = instance.Desired.ArtifactRef;

        // The same version, resolved here again: what it reads from its slot and its dependencies may have changed.
        var placed = await new DeliveryPlacementResolver(
                specs, components, resources, systems, blueprints, environments, environmentInstances, rules,
                workloadInstances, targets, artifacts)
            .PlaceAsync(
                run.Spec, run.Version, instance.SubjectRef.Type, instance.SubjectRef.Id,
                await PlacementContexts.BuildSubjectIdentityAsync(
                    instance.SubjectRef.Type, instance.SubjectRef.Id, components, resources, cancellationToken),
                run.Planned, actorId, cancellationToken);

        if (placed.Instance is not { } placement)
        {
            throw new OrchestratorDomainException(
                placed.Incomplete.FirstOrDefault() ?? $"Slot '{instance.SlotName}' takes no new work now, so nothing is placed there.");
        }

        // A placement made again after a teardown names no build. It runs the build it ran before.
        if (build is not null && placement.Desired.ArtifactRef != build)
        {
            placement.SetDesiredState(placement.Desired.WithArtifact(build), actorId);
            workloadInstances.Update(placement);
        }

        var workflow = await starter.MakeApplyAsync(
            ReleaseWorkflow.Redeploy(placement.SubjectRef, run.Group, actorId), actorId, cancellationToken, imports);

        return workflow.Id;
    }

    private async ValueTask<IReadOnlyList<ResourceImport>> ImportsAsync(
        WorkloadInstance instance, IReadOnlyList<string> adopt, CancellationToken ct)
    {
        if (adopt.Count == 0)
            return [];

        var outside = (await ResourcesOutsideState.FoundByDriftCheckAsync(instance, executions, ct))
            .ToDictionary(found => found.Address, StringComparer.Ordinal);

        return
        [
            .. adopt.Distinct(StringComparer.Ordinal).Select(address => outside.TryGetValue(address, out var found)
                ? new ResourceImport(found.Address, found.ExistingId)
                : throw new OrchestratorDomainException(
                    $"The latest drift check here found nothing outside the state at '{address}', so there is nothing to "
                    + "adopt there. Check for drift again."))
        ];
    }
}

/// <summary>The version in force, redeployed at one placement.</summary>
/// <param name="Planned">The slot, as the version's delivery plan asks for it.</param>
/// <param name="Group">The group that plans and applies it.</param>
internal sealed record VersionRedeploy(
    InstanceSpec Spec, InstanceSpecVersion Version, PlannedInstanceDto Planned, ReleaseStepGroup Group);

/// <summary>
/// Whether the spec version in force may be redeployed at a placement, and the group that would run it. The request and
/// the next step that offers it both use this one check, so a page offers only what the request accepts.
/// </summary>
/// <remarks>Policy is not asked here: it is asked as the run is made, and again about its plan (ADR006).</remarks>
public sealed class RedeployCheck(
    IInstanceSpecReader specs,
    IComponentReader components,
    IResourceReader resources,
    ISoftwareSystemReader systems,
    IBlueprintReader blueprints,
    IEnvironmentReader environments,
    IEnvironmentInstanceReader environmentInstances,
    IPlacementRuleReader rules,
    IWorkloadInstanceReader workloadInstances,
    IArtifactReader artifacts,
    IGroupExecutionReader executions,
    IWorkflowReader workflows)
{
    /// <summary>Why the version in force may not be redeployed at <paramref name="instance"/> now, or the run.</summary>
    internal async ValueTask<(string? Refusal, VersionRedeploy? Run)> CheckAsync(WorkloadInstance instance, CancellationToken ct)
    {
        if (instance.Lifecycle == InstanceLifecycle.TearingDown)
            return ("It is being torn down. Redeploy it once the teardown has finished.", null);

        if (await specs.GetBySubjectIdAsync(instance.SubjectRef.Id, ct) is not { EffectiveVersion: { } version } spec)
            return ("No published version is in force, so there is nothing to redeploy.", null);

        if (await environments.GetAsync(instance.EnvironmentRef.Id, ct) is not { } environment
            || await environmentInstances.GetForSlotAsync(instance.EnvironmentRef.Id, instance.SlotName, ct) is not { } destination)
        {
            return ($"Slot '{instance.SlotName}' is not built, so nothing can run there.", null);
        }

        var plan = await DeliveryPlanResolver.BuildAsync(
            instance.SubjectRef.Id, instance.SubjectRef.Type, specs, components, resources, systems, blueprints, environments,
            environmentInstances, rules, workloadInstances, ct, version.Id);

        var planned = plan.Wanted.FirstOrDefault(wanted =>
            wanted.EnvironmentId == environment.Id
            && string.Equals(wanted.SlotName, instance.SlotName, StringComparison.Ordinal));

        if (planned is null)
            return (DeliveryPlacementResolver.WhyNotHere(plan, version.VersionTag, environment.Id, instance.SlotName), null);

        // Only a release takes a version along its path, past the gates of the environments before this one.
        if (instance.Desired.InstanceSpecVersionRef?.Id != version.Id)
        {
            return ($"Version {version.VersionTag} is in force, and this placement was last given another version. A "
                    + $"release of {version.VersionTag} brings it here.", null);
        }

        if (await AbandonedAsync(instance, ct) is { } abandoned)
            return (abandoned, null);

        if (await BuildRefusalAsync(instance, ct) is { } unusable)
            return (unusable, null);

        if (environment.ReleasesFrozen)
            return (ReleaseHoldCheck.Frozen(environment), null);

        if (spec.SuspendsReleasesInto(environment.Id, environment.Stage))
            return (ReleaseHoldCheck.Suspended(spec, environment), null);

        var placedAgain = instance.Lifecycle == InstanceLifecycle.TornDown;

        if (placedAgain
                ? !SlotAdmission.AcceptsNewWork(environment, destination)
                : !SlotAdmission.TakesRollouts(environment, destination))
        {
            return ($"{SlotAdmission.WhyNotSchedulable(environment, destination)}, so nothing runs there now.", null);
        }

        if (await blueprints.GetVersionByIdAsync(planned.BlueprintVersionId, ct) is not { } blueprintVersion)
            return ("The blueprint version it names no longer exists.", null);

        if (await InstanceWorkflowStarter.RefusalAtAsync(
                executions, instance.Id, $"'{environment.Name}/{instance.SlotName}'", ct) is { } busy)
        {
            return (busy, null);
        }

        var group = new ReleaseStepGroup(
            instance.Type,
            instance.ToRef(),
            instance.EnvironmentRef,
            instance.SlotName,
            BlueprintToolResolver.TypeOf(blueprintVersion),
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
            environment.EffectiveVersion is { } effective
                ? EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, effective.Id)
                : instance.Desired.EnvironmentVersionRef,
            EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, version.Id),
            artifactRef: instance.Desired.ArtifactRef);

        return (null, new VersionRedeploy(spec, version, planned, group));
    }

    /// <summary>
    /// Why <paramref name="redeploy"/>, a redeploy that ended short, may not be retried now; null where it may. A
    /// retry deploys here as the first attempt did, so it is refused by the same rules. It is refused too where the
    /// placement asks for something else by now, since the attempt would deploy what was asked for before.
    /// </summary>
    internal async ValueTask<string?> RetryRefusalAsync(ReleaseWorkflow redeploy, CancellationToken ct)
    {
        var group = redeploy.InstanceStepGroups.OfType<ReleaseStepGroup>().Single();

        if (await workloadInstances.GetAsync(group.RequireInstance().Id, ct) is not { } instance)
            return "The placement it ran at no longer exists.";

        var (refusal, run) = await CheckAsync(instance, ct);

        if (run is null)
            return refusal;

        return instance.Lifecycle == InstanceLifecycle.TornDown
               || run.Group.SpecVersionRef != group.SpecVersionRef
               || run.Group.ArtifactRef != group.ArtifactRef
            ? "What this placement asks for has changed since. Redeploy the version in force there instead."
            : null;
    }

    /// <summary>
    /// Why what the latest release here asked for is not run: a person gave that release up before it deployed here.
    /// The placement still asks for it, so redeploying it would bring back what they stopped.
    /// </summary>
    private async ValueTask<string?> AbandonedAsync(WorkloadInstance instance, CancellationToken ct)
    {
        var latest = (await executions.ListEndedAtAsync(instance.Id, ct))
            .Where(execution => execution is { GroupType: StepGroupType.Release, IsReached: true })
            .MaxBy(execution => execution.EndedAt);

        return latest is { HasPassed: false }
               && await workflows.GetAsync(latest.WorkflowId, ct) is ReleaseWorkflow { AbandonedAt: not null } release
            ? release.RetryRefusal()
            : null;
    }

    private async ValueTask<string?> BuildRefusalAsync(WorkloadInstance instance, CancellationToken ct)
    {
        if (instance.Type != InstanceType.Component)
            return null;

        if (instance.Desired.ArtifactRef is not { } build || await artifacts.GetAsync(build.Id, ct) is not { } artifact)
            return "No build has been released here, so there is nothing to redeploy. Release one.";

        return artifact.IsDeployable
            ? null
            : $"Artifact '{artifact.Coordinate}' is {artifact.Status} and cannot be deployed."
              + (artifact.QuarantineReason is { } reason ? $" {reason}" : string.Empty);
    }
}
