using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Abstractions;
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
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

// ── Making one ──

/// <summary>The release that was made, and what it is called.</summary>
public sealed record CreateComponentReleaseResult(Guid Id, string Name);

/// <summary>
/// A release of one component: one build and one spec version, walked along the path that version declares, or the one
/// its intent implies (ADR015). It is one release workflow, laid out when it is made, and it starts at once.
/// </summary>
/// <remarks>
/// <para>
/// <b>Made as the person who asked.</b> So that person can never give the destinations' and the plans' approvals. Each
/// destination asks on-release policy, which reads the build. Then it waits for the people the policy names and for
/// the destination to be free. Only then does it place the component there and move it to the build.
/// </para>
/// <para>
/// <b>From here on, the path belongs to the release.</b> A slot that is draining now is refused. A slot added later is
/// not reached. A slot emptied later is passed over when its destination is entered. To stop the component's releases
/// where they are, suspend them.
/// </para>
/// </remarks>
/// <param name="SpecVersionId">The spec version it walks the component with; when omitted, the one in force.</param>
[RequiresPermission(PermissionNames.DeliveryReleasesWrite)]
public sealed record CreateComponentReleaseCommand(
    Guid ComponentId,
    Guid ArtifactId,
    Guid? SpecVersionId = null,
    string? Description = null)
    : ICommand<CreateComponentReleaseCommand, CreateComponentReleaseResult>;

internal sealed class CreateComponentReleaseCommandHandler(
    IComponentRepository components,
    IResourceRepository resources,
    ISoftwareSystemRepository systems,
    IArtifactRepository artifacts,
    IInstanceSpecRepository specs,
    IBlueprintRepository blueprints,
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository environmentInstances,
    IPlacementRuleRepository rules,
    IWorkloadInstanceRepository workloadInstances,
    IStateFileReader stateFiles,
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<CreateComponentReleaseCommand, ValueTask<CreateComponentReleaseResult>>
{
    public async ValueTask<CreateComponentReleaseResult> Handle(
        CreateComponentReleaseCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var component = await components.GetAsync(request.ComponentId, cancellationToken)
            ?? throw new NotFoundException("Component", request.ComponentId);

        await ownership.EnsureReachesAsync(component.OwnerId, component.Name.ToString(), cancellationToken);

        var artifact = await artifacts.GetAsync(request.ArtifactId, cancellationToken)
            ?? throw new NotFoundException("Artifact", request.ArtifactId);

        if (artifact.ComponentRef.Id != component.Id)
            throw new OrchestratorDomainException($"That build is not one of {component.Name}'s.");

        if (!artifact.IsDeployable)
            throw new OrchestratorDomainException($"That build is {artifact.Status} and cannot be released.");

        var specVersionRef = await ReleaseVersionCheck.SpecVersionAsync(
            specs, environments, environmentInstances, component, request.SpecVersionId, cancellationToken);
        var spec = (await specs.GetBySubjectIdAsync(component.Id, cancellationToken))!;
        var version = spec.FindVersion(specVersionRef.Id)!;

        if (await ReleasePathResolver.OfAsync(version, environments, cancellationToken) is not { } path)
        {
            throw new OrchestratorDomainException(
                $"Spec version {version.VersionTag} of {component.Name} names nowhere to run, so a release has nowhere to go.");
        }

        var plan = await DeliveryPlanResolver.BuildAsync(
            component.Id, CatalogEntityTypes.Component, specs, components, resources, systems, blueprints, environments,
            environmentInstances, rules, workloadInstances, cancellationToken, version.Id);

        var groups = await new ReleaseWorkflowStarter(
                environments, environmentInstances, blueprints, workloadInstances, specs, components, stateFiles)
            .GroupsAsync(spec, version, path, plan, artifact.ToRef(), cancellationToken);

        var name = await ReleaseNameResolver.NameForAsync(
            workflows, component.Name, ReleaseNameResolver.VersionOf(artifact.Tag, artifact.Digest), cancellationToken);

        var id = ReleaseWorkflowStarter.Make(
            ReleaseWorkflow.AlongPath(
                component.ToRef(), specVersionRef, groups, actorId, name.ToString(), artifact.ToRef(), request.Description),
            workflows, executions, actorId);

        return new CreateComponentReleaseResult(id, name.ToString());
    }
}

/// <summary>
/// Makes the release of a published resource spec version: one release workflow along the version's path (ADR015). It
/// is laid out from the path as it is now. There is a destination group per node, and a deploy group per slot that the
/// version places there. For each environment where the version no longer names a placement, there is a leaving group,
/// and a teardown group per placement.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sent by publishing, never by a person.</b> It is made as the person who published, so that person can never give
/// the destinations' and the plans' approvals. It is idempotent: for a version that already has a release, it returns
/// that release. A version that names nowhere makes no release.
/// </para>
/// <para>
/// <b>From here on, the path belongs to the release.</b> A version that places into a slot that is draining now is
/// refused. A slot added later is not reached. A slot emptied later is passed over when its destination is entered.
/// Nothing is placed yet: a placement is made, or found, when its destination is entered.
/// </para>
/// </remarks>
/// <returns>The release workflow's id, or <see cref="Guid.Empty"/> where the version names nowhere.</returns>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record ReleaseResourceVersionCommand(Guid ResourceId, Guid SpecVersionId)
    : ICommand<ReleaseResourceVersionCommand>;

internal sealed class ReleaseResourceVersionCommandHandler(
    IResourceReader resources,
    IInstanceSpecReader specs,
    IComponentReader components,
    ISoftwareSystemReader systems,
    IBlueprintReader blueprints,
    IEnvironmentReader environments,
    IEnvironmentInstanceReader environmentInstances,
    IPlacementRuleReader rules,
    IWorkloadInstanceReader workloadInstances,
    IStateFileReader stateFiles,
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions) : IRequestHandler<ReleaseResourceVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ReleaseResourceVersionCommand request, CancellationToken cancellationToken)
    {
        var resource = await resources.GetAsync(request.ResourceId, cancellationToken)
            ?? throw new NotFoundException("Resource", request.ResourceId);

        var spec = await specs.GetBySubjectIdAsync(resource.Id, cancellationToken)
            ?? throw new NotFoundException("Instance Spec", resource.Id);

        var version = spec.FindVersion(request.SpecVersionId)
            ?? throw new NotFoundException("InstanceSpecVersion", request.SpecVersionId);

        var versionRef = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, version.Id);

        // Asked again, as a trigger delivered twice asks: the version already has its release.
        var made = await workflows.ListLatestAsync(WorkflowType.Release, [resource.ToRef()], take: 50, cancellationToken);

        if (made.OfType<ReleaseWorkflow>().FirstOrDefault(workflow => workflow.SpecVersionRef == versionRef) is { } released)
            return released.Id;

        if (await ReleasePathResolver.OfAsync(version, environments, cancellationToken) is not { } path)
            return Guid.Empty;

        await ReleaseVersionCheck.RefuseDrainingDestinationsAsync(
            environments, environmentInstances, resource.Name, version, cancellationToken);

        var plan = await DeliveryPlanResolver.BuildAsync(
            resource.Id, CatalogEntityTypes.Resource, specs, components, resources, systems, blueprints, environments,
            environmentInstances, rules, workloadInstances, cancellationToken, version.Id);

        var groups = await new ReleaseWorkflowStarter(
                environments, environmentInstances, blueprints, workloadInstances, specs, components, stateFiles)
            .GroupsAsync(spec, version, path, plan, artifactRef: null, cancellationToken);

        var name = await ReleaseNameResolver.NameForAsync(workflows, resource.Name, version.VersionTag, cancellationToken);

        return ReleaseWorkflowStarter.Make(
            ReleaseWorkflow.AlongPath(resource.ToRef(), versionRef, groups, version.PublishedById, name.ToString()),
            workflows, executions, version.PublishedById);
    }
}

// ── Abandoning one ──

/// <summary>
/// Abandons a release along a path, with a reason. Every group of it that has not ended is cancelled with the reason,
/// and nothing after them is reached. It is refused once the release has reached production, and once it has ended.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryReleasesWrite)]
public sealed record AbandonReleaseCommand(Guid Id, string Reason) : ICommand<AbandonReleaseCommand>;

internal sealed class AbandonReleaseCommandHandler(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    SubjectRepositories subjects,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<AbandonReleaseCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AbandonReleaseCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var release = await workflows.GetAsync(request.Id, cancellationToken) as ReleaseWorkflow
            ?? throw new NotFoundException(ReleaseReader.EntityType, request.Id);

        await DestinationActContext.EnsureReachesAsync(release, subjects, ownership, cancellationToken);

        release.Abandon(request.Reason, actorId);

        foreach (var execution in await executions.ListForAttemptAsync(release.Id, release.LatestAttempt!.Sequence, cancellationToken))
        {
            if (!execution.IsEnded)
                execution.RequestCancel(request.Reason, actorId);
        }

        return release.Id;
    }
}

// ── Triggers ──

/// <summary>Makes the release a published resource spec version asks for, in this service.</summary>
internal sealed class ResourceReleaseTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.ResourceRelease;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (ResourceReleaseRequest)argument;

        acting.TurnOn();

        try
        {
            await mediator.Send(new ReleaseResourceVersionCommand(request.ResourceId, request.SpecVersionId), cancellationToken);
        }
        catch (RuleViolationException)
        {
            // A version that places into a draining slot makes no release; its owner is told so by its readiness.
        }
    }
}
