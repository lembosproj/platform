using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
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
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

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

        instance.Reinstate(EnvironmentDesiredState.For(version, slot), version.EffectiveTargetsFor(slot), actorId);
        repository.Update(instance);

        await EnvironmentLevelBuild.BuildAsync(
            environment, version, [instance], repository, blueprints, starter, actorId, cancellationToken);

        return instance.Id;
    }
}

/// <summary>
/// Builds a torn-down environment again, from the version in force: its foundation and every torn-down slot that
/// version declares, as one provision (ADR012).
/// </summary>
/// <remarks>
/// <para>Returns the environment's id.</para>
/// <para>
/// This is its own action, as a slot's Recreate is: publishing leaves what somebody destroyed alone. It does not ask
/// per slot, because no slot stands without its foundation. A slot torn down on its own, under a standing foundation,
/// comes back with its Recreate instead.
/// </para>
/// <para>
/// Refused where the environment is not torn down, is archived, or has no version in force; where that version
/// declares none of the slots the teardown took down; where before-deploy policy blocks the build; and where other
/// work is building a level it would build.
/// </para>
/// </remarks>
/// <param name="Id">The environment.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentInstancesWrite)]
public sealed record RebuildEnvironmentCommand(Guid Id) : ICommand<RebuildEnvironmentCommand>;

internal sealed class RebuildEnvironmentCommandHandler(
    IEnvironmentInstanceRepository repository,
    IEnvironmentRepository environments,
    IBlueprintReader blueprints,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<RebuildEnvironmentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RebuildEnvironmentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var environment = await EnvironmentHandlers.LoadAsync(environments, ownership, request.Id, cancellationToken);

        var slots = await EnvironmentLevelBuild.ReinstateTornDownAsync(environment, repository, actorId, cancellationToken);

        await EnvironmentLevelBuild.BuildAsync(
            environment, environment.EffectiveVersion!, slots, repository, blueprints, starter, actorId, cancellationToken);

        return environment.Id;
    }
}

/// <summary>
/// Building an environment's levels again after a teardown took them: a slot's Recreate, a Rebuild of the whole
/// environment, and Publish and rebuild (ADR012).
/// </summary>
internal static class EnvironmentLevelBuild
{
    /// <summary>
    /// Asks every torn-down slot that the version in force declares to be built again, and returns them. The provision
    /// that builds them is made by the caller: a Rebuild makes its own, and a publish leaves it to its version's.
    /// </summary>
    /// <exception cref="OrchestratorDomainException">
    /// The environment is not torn down, or cannot be rebuilt (<see cref="EnvironmentRebuild.Refusal"/>).
    /// </exception>
    internal static async ValueTask<IReadOnlyList<SlotInstance>> ReinstateTornDownAsync(
        Environment environment,
        IEnvironmentInstanceRepository instances,
        Guid actorId,
        CancellationToken ct)
    {
        var foundation = await instances.GetFoundationAsync(environment.Id, ct);

        if (!EnvironmentRebuild.IsTornDown(foundation?.Lifecycle))
        {
            throw new OrchestratorDomainException(foundation?.Lifecycle == InstanceLifecycle.TearingDown
                ? $"'{environment.Name}' is still being torn down. Rebuild it once the teardown has finished."
                : $"'{environment.Name}' is not torn down: its foundation stands, or was never built. A slot torn down "
                  + "on its own comes back with its Recreate.");
        }

        var version = environment.EffectiveVersion;
        var slots = await instances.GetForEnvironmentAsync(environment.Id, ct);
        var names = EnvironmentRebuild.SlotsOf(
            slots.Select(slot => (slot.SlotName, slot.Lifecycle)), version?.Slots.Select(slot => slot.Name) ?? []);

        if (EnvironmentRebuild.Refusal(
                environment.Name.ToString(), environment.Status == EnvironmentStatus.Archived, version?.VersionTag, names)
            is { } refusal)
        {
            throw new OrchestratorDomainException(refusal);
        }

        var reinstated = slots.Where(slot => names.Contains(slot.SlotName)).ToList();

        foreach (var slot in reinstated)
        {
            var declared = version!.FindSlot(slot.SlotName)!;
            slot.Reinstate(EnvironmentDesiredState.For(version, declared), version.EffectiveTargetsFor(declared), actorId);
            instances.Update(slot);
        }

        return reinstated;
    }

    /// <summary>
    /// Makes the provision that builds <paramref name="slots"/> from <paramref name="version"/>: the foundation first,
    /// where what stands there is not what the version asks for, then each slot's own level in the order the slots
    /// depend on one another. Slots that build nothing of their own on a standing foundation stand at once.
    /// </summary>
    /// <param name="slots">The slots to build, each reinstated already.</param>
    internal static async ValueTask BuildAsync(
        Environment environment,
        EnvironmentVersion version,
        IReadOnlyList<SlotInstance> slots,
        IEnvironmentInstanceRepository instances,
        IBlueprintReader blueprints,
        InstanceWorkflowStarter starter,
        Guid actorId,
        CancellationToken ct)
    {
        var foundation = await FoundationInstanceResolver.EnsureAsync(environment, version, instances, actorId, ct);
        var foundationStands = EnvironmentLevelRecorder.FoundationStands(environment, version, foundation);

        if (foundationStands)
        {
            if (!foundation.Observed.Matches(foundation.Desired))
            {
                foundation.RecordObservedState(
                    EnvironmentObservedState.FoundationBuilt(version, foundation.Desired), DateTimeOffset.UtcNow, actorId);
                instances.Update(foundation);
            }

            foreach (var slot in slots)
                EnvironmentLevelRecorder.CarryFoundationOutputs(slot, foundation, instances, actorId);
        }

        // Both levels are built from the one blueprint version, which a foundation that does not stand has.
        var building = await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, ct)
                       ?? throw new NotFoundException("BlueprintVersion", version.BlueprintVersionRef.Id);

        if (foundationStands && !building.HasSlotLevel)
        {
            foreach (var slot in slots)
            {
                slot.RecordObservedState(
                    EnvironmentObservedState.SlotBuilt(version, version.FindSlot(slot.SlotName)!, slot.Desired),
                    DateTimeOffset.UtcNow, actorId);
            }

            return;
        }

        if (!building.IsRunnable)
        {
            throw new OrchestratorDomainException(
                $"The environment blueprint version '{building.VersionTag}' cannot build anything: it is "
                + $"{building.Status} and its source is {building.AvailabilityStatus}.");
        }

        var environmentRef = environment.ToRef();
        var versionRef = EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, version.Id);
        var buildingRef = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, building.Id);
        var bySlot = slots.ToDictionary(slot => slot.SlotName, StringComparer.Ordinal);

        // In the order the slots depend on one another, so each slot's group is laid out after the groups it follows.
        var ordered = SlotOrder.Rounds(version.Slots
                .Where(slot => bySlot.ContainsKey(slot.Name))
                .Select(slot => new OrderedSlot(slot.Name, slot.DependsOn)))
            .SelectMany(round => round)
            .ToList();

        var groups = new List<ProvisionStepGroup>();

        if (!foundationStands)
        {
            groups.Add(new ProvisionStepGroup(
                InstanceType.Foundation, foundation.ToRef(), environmentRef, ordered[0],
                BlueprintToolResolver.TypeOf(building), buildingRef, versionRef, specVersionRef: null));
        }

        // A slot level reads the foundation's outputs — the cluster it puts a namespace on — so it waits for it.
        if (building.HasSlotLevel)
        {
            var foundationKeys = groups.Select(group => group.Key).ToList();
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var name in ordered)
            {
                var after = version.FindSlot(name)!.DependsOn.Where(keys.ContainsKey).Select(before => keys[before]);

                var group = new ProvisionStepGroup(
                    InstanceType.Slot, bySlot[name].ToRef(), environmentRef, name,
                    BlueprintToolResolver.TypeOf(building, slotLevel: true), buildingRef, versionRef, specVersionRef: null,
                    after: [.. foundationKeys, .. after]);

                keys[name] = group.Key;
                groups.Add(group);
            }
        }

        foreach (var group in groups)
        {
            var at = group.Level == InstanceType.Foundation
                ? $"the foundation of '{environment.Name}'"
                : $"'{environment.Name}/{group.SlotName}'";

            if (await starter.RefusalAtAsync(group, at, ct) is { } busy)
                throw new OrchestratorDomainException(busy);
        }

        await starter.MakeApplyAsync(ProvisionWorkflow.For(environmentRef, groups, actorId), actorId, ct);
    }
}
