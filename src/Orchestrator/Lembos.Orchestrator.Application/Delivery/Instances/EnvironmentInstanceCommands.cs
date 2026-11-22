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
/// Records the intent to realise one slot of an environment from its effective version.
/// </summary>
/// <remarks>
/// The desired state is derived from the environment rather than accepted from the caller. A caller
/// able to name the version being realised could record a realisation of something the environment
/// never published, and the pin is the whole basis of environment drift.
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentInstancesWrite)]
public sealed record RealiseEnvironmentSlotCommand(
    Guid EnvironmentId,
    string SlotName,
    Guid OwnerId,
    string? InputsJson = null) : ICommand<RealiseEnvironmentSlotCommand>;

internal sealed class RealiseEnvironmentSlotCommandHandler(
    IEnvironmentInstanceRepository repository,
    IEnvironmentRepository environments,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RealiseEnvironmentSlotCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RealiseEnvironmentSlotCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var environment = await environments.GetAsync(request.EnvironmentId, cancellationToken)
            ?? throw new NotFoundException("Environment", request.EnvironmentId);

        await ownership.EnsureReachesAsync(
            request.OwnerId, $"{environment.Name}/{request.SlotName}", cancellationToken);

        var version = environment.EffectiveVersion
            ?? throw new OrchestratorDomainException(
                $"Environment '{environment.Name}' has no published version, so there is nothing to "
                + "realise. Publish a version first.");

        var slot = version.FindSlot(request.SlotName)
            ?? throw new OrchestratorDomainException(
                $"Version '{version.VersionTag}' of '{environment.Name}' declares no slot "
                + $"'{request.SlotName}'. Declared: {string.Join(", ", version.DescribeSlots())}.");

        // One realisation per slot: the pair is the instance's identity, so a second would give the
        // same destination two desired states with nothing to choose between them.
        if (await repository.GetForSlotAsync(environment.Id, slot.Name, cancellationToken) is not null)
        {
            throw new OrchestratorDomainException(
                $"Slot '{slot.Name}' of '{environment.Name}' is already realised.");
        }

        var desired = EnvironmentDesiredState.For(
            version,
            slot,
            request.InputsJson);

        var instance = new SlotInstance(
            environment.ToRef(), slot.Name, desired, request.OwnerId, actorId);

        repository.Add(instance);
        return instance.Id;
    }
}

/// <summary>
/// Resolves a realisation again against its environment's current effective version. A republish makes this
/// necessary, and this is what turns the change into visible drift.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentInstancesWrite)]
public sealed record SetEnvironmentInstanceDesiredStateCommand(
    Guid Id,
    string? InputsJson = null) : ICommand<SetEnvironmentInstanceDesiredStateCommand>;

internal sealed class SetEnvironmentInstanceDesiredStateCommandHandler(
    IEnvironmentInstanceRepository repository,
    IEnvironmentRepository environments,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<SetEnvironmentInstanceDesiredStateCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        SetEnvironmentInstanceDesiredStateCommand request,
        CancellationToken cancellationToken)
    {
        var instance = await EnvironmentInstanceHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        var environment = await environments.GetAsync(instance.EnvironmentRef.Id, cancellationToken)
            ?? throw new NotFoundException("Environment", instance.EnvironmentRef.Id);

        var version = environment.EffectiveVersion
            ?? throw new OrchestratorDomainException(
                $"Environment '{environment.Name}' has no published version to resolve against.");

        var slot = version.FindSlot(instance.SlotName)
            ?? throw new OrchestratorDomainException(
                $"Version '{version.VersionTag}' of '{environment.Name}' no longer declares slot "
                + $"'{instance.SlotName}', so there is nothing to resolve it against.");

        var desired = EnvironmentDesiredState.For(
            version,
            slot,
            request.InputsJson);

        instance.SetDesiredState(desired, principal.PrincipalId);

        repository.Update(instance);
        return instance.Id;
    }
}

/// <summary>
/// Binds a realisation to the execution targets that its environment version names for its slot, where they are not
/// bound yet.
/// </summary>
/// <remarks>
/// The targets are not accepted from the caller. They are read from the version, so a binding can never name something
/// the environment does not name. The aggregate refuses to move a key that is already bound, because moving a live
/// destination is a transition, not a new resolution.
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentInstancesWrite)]
public sealed record BindEnvironmentInstanceTargetCommand(Guid Id)
    : ICommand<BindEnvironmentInstanceTargetCommand>;

internal sealed class BindEnvironmentInstanceTargetCommandHandler(
    IEnvironmentInstanceRepository repository,
    IEnvironmentRepository environments,
    IExecutionTargetRepository targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<BindEnvironmentInstanceTargetCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        BindEnvironmentInstanceTargetCommand request,
        CancellationToken cancellationToken)
    {
        var instance = await EnvironmentInstanceHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        var environment = await environments.GetAsync(instance.EnvironmentRef.Id, cancellationToken)
            ?? throw new NotFoundException("Environment", instance.EnvironmentRef.Id);

        var version = environment.FindVersion(instance.Desired.EnvironmentVersionRef.Id)
            ?? throw new OrchestratorDomainException(
                "The version this realisation pins is no longer on its environment.");

        var slot = version.FindSlot(instance.SlotName)
            ?? throw new OrchestratorDomainException(
                $"The version this realisation pins no longer declares slot '{instance.SlotName}'.");

        // Read, not searched for. The version named the targets and publishing checked them, so the only questions
        // left are whether those not bound yet still exist and will take work. One already bound stays as it is.
        var effective = version.EffectiveTargetsFor(slot);

        foreach (var entry in effective.Where(entry => instance.Targets.All(bound => bound.Key != entry.Key)))
        {
            var target = await targets.GetAsync(entry.TargetRef.Id, cancellationToken)
                ?? throw new OrchestratorDomainException(
                    $"Slot '{slot.Name}' of '{environment.Name}' names execution target "
                    + $"'{entry.TargetRef.Id}' for {entry.Key}, which no longer exists.");

            // Separated because they need different fixes: a decommissioned target means the slot has
            // to be republished somewhere else, while a draining one means waiting or adding capacity.
            if (!target.IsAcceptingWork)
            {
                throw new OrchestratorDomainException(
                    target.Status == ExecutionTargetStatus.Decommissioned
                        ? $"Execution target '{target.Name}' is decommissioned, so slot '{slot.Name}' "
                          + $"of '{environment.Name}' cannot be realised there."
                        : $"Execution target '{target.Name}' is draining and is not accepting new work, "
                          + $"so slot '{slot.Name}' of '{environment.Name}' cannot be realised yet.");
            }
        }

        instance.BindTargets(effective, principal.PrincipalId);

        repository.Update(instance);
        return instance.Id;
    }
}

/// <summary>
/// Brings a torn-down slot back, built from the version in force.
/// <para>Returns the id of the slot's instance.</para>
/// </summary>
/// <remarks>
/// This is its own action, because publishing deliberately leaves a torn-down slot alone. A later publish should not
/// quietly rebuild a slot that somebody destroyed. The slot comes back as it is declared <em>now</em> — its
/// dimensions, its values and the target it runs on. A provision workflow made with it builds it. The workflow first
/// builds the foundation, where what stands there is not what the version asks for, and then the slot's own level
/// (ADR012). A slot that builds nothing of its own on a standing foundation stands at once.
/// <para>
/// Refused where the version in force no longer declares the slot, where pre-deploy policy blocks the build, and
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
