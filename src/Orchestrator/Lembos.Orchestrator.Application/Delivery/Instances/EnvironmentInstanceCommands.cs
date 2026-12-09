using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// Brings a torn-down slot back, built from the version in force.
/// </summary>
/// <remarks>
/// <para>Returns the id of the slot's instance.</para>
/// This is its own action, because publishing deliberately leaves a torn-down slot alone. A later publish should not
/// quietly rebuild a slot that somebody destroyed. The slot comes back as it is declared <em>now</em> — its
/// dimensions, its values and the target it runs on. A provision workflow made with it builds it. The workflow first
/// builds the foundation, where what stands there is not what the version asks for, and then the slot's own level
/// (ADR012). A slot that builds nothing of its own on a standing foundation stands at once.
/// <para>
/// Refused where the version in force no longer declares the slot, where before-deploy policy blocks the build, and
/// where other work is building the slot or the foundation.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentInstancesWrite)]
public sealed record RecreateEnvironmentInstanceCommand(Guid Id)
    : ICommand<RecreateEnvironmentInstanceCommand>;

internal sealed class RecreateEnvironmentInstanceCommandHandler(
    IEnvironmentInstanceRepository repository,
    IEnvironmentRepository environments,
    IBlueprintReader blueprints,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<RecreateEnvironmentInstanceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RecreateEnvironmentInstanceCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var instance = await EnvironmentInstanceHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        var environment = await environments.GetAsync(instance.EnvironmentRef.Id, cancellationToken)
            ?? throw new NotFoundException("Environment", instance.EnvironmentRef.Id);

        if (environment.Status == EnvironmentStatus.Archived)
        {
            throw new OrchestratorDomainException(
                $"'{environment.Name}' is archived, so nothing new is built in it. Restore it first.");
        }

        var version = environment.EffectiveVersion
            ?? throw new OrchestratorDomainException(
                $"'{environment.Name}' has no published version, so nothing says what to build.");

        var slot = version.FindSlot(instance.SlotName)
            ?? throw new OrchestratorDomainException(
                $"Version '{version.VersionTag}' no longer declares slot '{instance.SlotName}', so there is "
                + "nothing to recreate it as.");

        var desired = EnvironmentDesiredState.For(version, slot);
        instance.Reinstate(desired, version.EffectiveTargetsFor(slot), actorId);
        repository.Update(instance);

        var foundation = await FoundationInstanceResolver.EnsureAsync(
            environment, version, repository, actorId, cancellationToken);
        var foundationStands = EnvironmentLevelRecorder.FoundationStands(environment, version, foundation);

        if (foundationStands)
        {
            if (!foundation.Observed.Matches(foundation.Desired))
            {
                foundation.RecordObservedState(
                    EnvironmentObservedState.FoundationBuilt(version, foundation.Desired), DateTimeOffset.UtcNow, actorId);
                repository.Update(foundation);
            }

            EnvironmentLevelRecorder.CarryFoundationOutputs(instance, foundation, repository, actorId);
        }

        var blueprintVersion = await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, cancellationToken)
                               ?? throw new NotFoundException("BlueprintVersion", version.BlueprintVersionRef.Id);

        if (foundationStands && blueprintVersion is not { HasSlotLevel: true })
        {
            instance.RecordObservedState(EnvironmentObservedState.SlotBuilt(version, slot, desired), DateTimeOffset.UtcNow, actorId);
            return instance.Id;
        }

        await starter.MakeApplyAsync(
            ProvisionWorkflow.For(environment.ToRef(), await GroupsAsync(), actorId), actorId, cancellationToken);

        return instance.Id;

        async ValueTask<IReadOnlyList<ProvisionStepGroup>> GroupsAsync()
        {
            // Both levels are built from the one blueprint version, which a foundation that does not stand has.
            var building = blueprintVersion!;

            if (!building.IsRunnable)
            {
                throw new OrchestratorDomainException(
                    $"The environment blueprint version '{building.VersionTag}' cannot build anything: it is "
                    + $"{building.Status} and its source is {building.AvailabilityStatus}.");
            }

            var environmentRef = environment.ToRef();
            var versionRef = EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, version.Id);
            var buildingRef = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, building.Id);
            var groups = new List<ProvisionStepGroup>();

            if (!foundationStands)
            {
                groups.Add(new ProvisionStepGroup(
                    InstanceType.Foundation, foundation.ToRef(), environmentRef, instance.SlotName,
                    BlueprintToolResolver.TypeOf(building), buildingRef, versionRef, specVersionRef: null));
            }

            // A slot level reads the foundation's outputs — the cluster it puts a namespace on — so it waits for it.
            if (building.HasSlotLevel)
            {
                groups.Add(new ProvisionStepGroup(
                    InstanceType.Slot, instance.ToRef(), environmentRef, instance.SlotName,
                    BlueprintToolResolver.TypeOf(building, slotLevel: true), buildingRef, versionRef, specVersionRef: null,
                    after: [.. groups.Select(group => group.Key)]));
            }

            foreach (var group in groups)
            {
                if (await starter.RefusalAtAsync(
                        group, $"'{environment.Name}/{instance.SlotName}'", cancellationToken) is { } busy)
                {
                    throw new OrchestratorDomainException(busy);
                }
            }

            return groups;
        }
    }
}
