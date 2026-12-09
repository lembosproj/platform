using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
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
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// Returns a component's instance to an earlier deployment: a release workflow that deploys that deployment's build and
/// spec version again in the same slot, and ends what stands there as rolled back (ADR012).
/// <para>Returns the release workflow's id.</para>
/// </summary>
/// <remarks>
/// <para>
/// The person names the deployment by what made it, which is a group execution. What to deploy, and where, is read
/// from the instance, so a rollback cannot be asked for with the wrong build. The instance decides the choices: an
/// earlier deployment that was replaced, not rolled back or taken away, and that ran a build. The one that stands is
/// never a choice.
/// </para>
/// <para>
/// It is an apply like any other: the build must not be quarantined, the slot must take rollouts, and the instance must
/// be free. Before-deploy policy is asked of its plan and reads <c>instance.is-rollback</c>, so a policy may treat a
/// rollback differently. The placement and its desired build move to the deployment's spec version and build when the
/// rollback is asked for.
/// </para>
/// </remarks>
/// <param name="InstanceId">The component's instance in one slot.</param>
/// <param name="MadeById">What made the deployment to return to: its group execution's id.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record RollBackToDeploymentCommand(Guid InstanceId, Guid MadeById) : ICommand<RollBackToDeploymentCommand>;

internal sealed class RollBackToDeploymentCommandHandler(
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
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RollBackToDeploymentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RollBackToDeploymentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var instance = await workloadInstances.GetAsync(request.InstanceId, cancellationToken)
            ?? throw new NotFoundException("WorkloadInstance", request.InstanceId);

        if (instance.Type != InstanceType.Component)
            throw new OrchestratorDomainException("Only a component's instance is rolled back: a rollback returns to an earlier build.");

        var component = await SubjectReachCheck.EnsureReachesComponentAsync(
            components, ownership, instance.SubjectRef.Id, cancellationToken);

        var environment = await environments.GetAsync(instance.EnvironmentRef.Id, cancellationToken)
            ?? throw new NotFoundException("Environment", instance.EnvironmentRef.Id);

        var where = $"{component.Name} in '{environment.Name}/{instance.SlotName}'";

        if (instance.Deployment is null)
            throw new OrchestratorDomainException($"Nothing stands for {where}, so there is nothing to roll back.");

        var target = instance.FindDeployment(request.MadeById)
            ?? throw new OrchestratorDomainException(
                $"No deployment made by '{request.MadeById}' is remembered for {where}.");

        if (!instance.CanRollBackTo(target))
            throw new OrchestratorDomainException($"That deployment {WhyNot(target)}, so a rollback cannot return to it.");

        var destination = await environmentInstances.GetForSlotAsync(environment.Id, instance.SlotName, cancellationToken)
            ?? throw new NotFoundException("EnvironmentInstance", $"{environment.Name}/{instance.SlotName}");

        if (!SlotAdmission.TakesRollouts(environment, destination))
            throw new OrchestratorDomainException($"{SlotAdmission.WhyNotSchedulable(environment, destination)}, and takes no rollouts.");

        var artifact = await artifacts.GetAsync(target.ArtifactRef!.Id, cancellationToken)
            ?? throw new NotFoundException("Artifact", target.ArtifactRef.Id);

        // Quarantine exists to stop a build from shipping, a rollback's as much as any other's.
        if (!artifact.IsDeployable)
        {
            throw new OrchestratorDomainException(
                $"Artifact '{artifact.Coordinate}' is {artifact.Status} and cannot be deployed."
                + (artifact.QuarantineReason is { } reason ? $" {reason}" : string.Empty));
        }

        // The placement follows the deployment's spec version, which also says which blueprint version deploys it.
        var placed = await new DeliveryPlacementResolver(
                specs, components, resources, systems, blueprints, environments, environmentInstances, rules,
                workloadInstances, targets, artifacts)
            .EnsureForRolloutAsync(
                component.Id, environment.Id, instance.SlotName, actorId, cancellationToken, target.SpecVersionRef?.Id);
        var placement = placed.Instance!;

        var version = await blueprints.GetVersionByIdAsync(placement.Desired.BlueprintVersionRef.Id, cancellationToken)
            ?? throw new NotFoundException("BlueprintVersion", placement.Desired.BlueprintVersionRef.Id);

        var group = new ReleaseStepGroup(
            InstanceType.Component,
            placement.ToRef(),
            EntityRef.To(DeliveryEntityTypes.Environment, environment.Id),
            destination.SlotName,
            BlueprintToolResolver.TypeOf(version),
            placement.Desired.BlueprintVersionRef,
            destination.Desired.EnvironmentVersionRef
            ?? (environment.EffectiveVersion is { } effective
                ? EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, effective.Id)
                : null),
            placement.Desired.InstanceSpecVersionRef,
            artifactRef: artifact.ToRef(),
            rollbackTo: target.MadeBy);

        if (await starter.RefusalAtAsync(group, where, cancellationToken) is { } busy)
            throw new OrchestratorDomainException(busy);

        // What should run here is now that build: intent, recorded when the rollback is asked for (ADR005).
        if (placement.Desired.ArtifactRef != artifact.ToRef())
        {
            placement.SetDesiredState(placement.Desired.WithArtifact(artifact.ToRef()), actorId);
            workloadInstances.Update(placement);
        }

        var rollback = await starter.MakeApplyAsync(
            ReleaseWorkflow.RollBack(EntityRef.To(CatalogEntityTypes.Component, component.Id), group, actorId),
            actorId,
            cancellationToken);

        return rollback.Id;
    }

    private static string WhyNot(Deployment deployment) => deployment switch
    {
        { Stands: true } => "is what stands now",
        { Ending: DeploymentEnding.RolledBack } => "was rolled back",
        { Ending: DeploymentEnding.Decommissioned } => "was taken away",
        { ArtifactRef: null } => "ran no build",
        _ => "ran the same build, spec version and blueprint version as what stands, so there is nothing to return to"
    };
}
