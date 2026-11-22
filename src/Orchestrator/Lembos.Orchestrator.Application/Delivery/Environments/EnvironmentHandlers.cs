using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// The alias on <c>Environment</c> is deliberate and unavoidable: the aggregate shares its name with
/// <see cref="System.Environment"/>, and an unqualified reference would silently resolve to the BCL type.
/// </summary>
internal static class EnvironmentHandlers
{
    internal const string EntityType = "Environment";

    internal static async ValueTask<Environment> LoadAsync(
        IEnvironmentReader repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct)
    {
        var environment = await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);
        await ownership.EnsureReachesAsync(environment.OwnerId, environment.Name.ToString(), ct);
        return environment;
    }

    internal static EnvironmentStage ToStage(string value)
    {
        if (!EnvironmentStage.TryParse(value, out var stage))
            throw new OrchestratorDomainException(
                $"'{value}' is not a valid environment stage. Accepted values: "
                + $"{string.Join(", ", EnvironmentStage.GetAll().Select(candidate => candidate.Value))}.");
        return stage;
    }

    internal static EntityRef ToBlueprintVersionRef(Guid blueprintVersionId) =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersionId);

    internal static IReadOnlyList<EnvironmentOutput> ToOutputs(IReadOnlyList<EnvironmentOutputDto>? outputs) =>
        outputs is null or []
            ? []
            : [.. outputs.Select(output => new EnvironmentOutput(output.Name, output.Json, output.Sensitive))];

    /// <summary>
    /// Realises every slot that the version in force declares and that has no realisation yet. Each new realisation is
    /// bound to the targets that the version says the slot runs on.
    /// </summary>
    /// <remarks>
    /// This makes publishing a complete action. The rollout that a publish queues plans each <i>realised</i> slot, and
    /// nothing else realises one. Without this step, a slot that a new version added would be declared but never
    /// built, and somebody would have to ask for it again by hand. It runs in the publish's own transaction, so the
    /// rollout that the publish triggers finds the new realisations.
    /// <para>
    /// A slot with any realisation, even a terminated one, is left alone. Bringing a torn-down slot back is a separate
    /// decision.
    /// </para>
    /// <para>
    /// <b>Subdividing drains the default.</b> A version that declares named slots beside the default slot subdivides
    /// the environment (<see cref="Environment.ReadinessOf"/>). The default slot's instance is drained in the same
    /// save. Nothing new is placed there while its occupants move to the named slots, and a later version drops it.
    /// </para>
    /// </remarks>
    internal static async ValueTask RealiseDeclaredSlotsAsync(
        Environment environment,
        IEnvironmentInstanceRepository instances,
        Guid actorId,
        CancellationToken ct)
    {
        if (environment.EffectiveVersion is not { } version)
            return;

        // The landing zone every slot stands on is realised with them: one per environment. What it is asked to be is
        // the version's provision's to say, when its turn comes.
        await FoundationInstanceResolver.GetOrAddAsync(environment, version, instances, actorId, ct);

        var existing = await instances.GetForEnvironmentAsync(environment.Id, ct);

        var standing = existing
            .Select(instance => instance.SlotName)
            .ToHashSet(StringComparer.Ordinal);

        if (version.Slots.Count > 1
            && version.Slots.FirstOrDefault(slot => slot.IsDefault) is { } subdivided
            && existing.FirstOrDefault(instance => instance.SlotName == subdivided.Name) is
            { State: not SlotState.Draining, Lifecycle: InstanceLifecycle.Pending or InstanceLifecycle.Live } replaced)
        {
            replaced.Drain(until: null, "The environment is subdivided into named slots.", actorId);
            instances.Update(replaced);
        }

        foreach (var slot in version.Slots.Where(slot => !standing.Contains(slot.Name)))
        {
            var instance = new SlotInstance(
                environment.ToRef(),
                slot.Name,
                EnvironmentDesiredState.For(version, slot),
                environment.OwnerId,
                actorId);

            // Publishing checked the targets; the realisation records them as the ones this slot is bound to.
            instance.BindTargets(version.EffectiveTargetsFor(slot), actorId);

            instances.Add(instance);
        }
    }

    /// <summary>
    /// The environment blueprint version that an environment version pins, with its blueprint. Everything placed there
    /// is checked against it and reads its fallbacks from it. Null when there is no version, or when the blueprint
    /// version or its blueprint cannot be found.
    /// </summary>
    internal static async ValueTask<(Guid BlueprintId, string Name, EnvironmentBlueprintVersion Version)?> BlueprintVersionAsync(
        EnvironmentVersion? version,
        IBlueprintReader blueprints,
        CancellationToken ct)
    {
        if (version is null
            || await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, ct) is not { } blueprintVersion
            || await blueprints.GetAsync(blueprintVersion.BlueprintId, ct) is not { } blueprint)
        {
            return null;
        }

        return (blueprint.Id, blueprint.Name.ToString(), blueprintVersion);
    }

    /// <summary>
    /// Checks that everything placed in this environment still fits the blueprint version that
    /// <paramref name="version"/> is built from. Its blueprint must be one that they name, and what they read must
    /// still be answered (ADR014).
    /// </summary>
    /// <remarks>
    /// This lets a landing zone drop a name only once nothing reads it, or once a fallback answers it. The check uses
    /// the blueprint version that each placement pins, and only the slots that the placement is in and that this
    /// version keeps.
    /// </remarks>
    internal static async ValueTask<IReadOnlyList<string>> StrandingProblemsAsync(
        Environment environment,
        EnvironmentVersion version,
        IBlueprintReader blueprints,
        IWorkloadInstanceReader workloadInstances,
        CancellationToken ct)
    {
        var standing = (await workloadInstances.GetByEnvironmentAsync(environment.Id, ct))
            .Where(instance => instance.Lifecycle != InstanceLifecycle.Terminated
                               && version.FindSlot(instance.SlotName) is not null)
            .GroupBy(instance => instance.Desired.BlueprintVersionRef.Id)
            .ToList();

        if (standing.Count == 0)
            return [];

        var environmentBlueprintVersion = await BlueprintVersionAsync(version, blueprints, ct);
        var problems = new List<string>();

        foreach (var group in standing)
        {
            if (await blueprints.GetVersionByIdAsync<WorkloadBlueprintVersion>(group.Key, ct) is not { } reader
                || await blueprints.GetAsync(reader.BlueprintId, ct) is not { } readerBlueprint)
            {
                continue;
            }

            problems.AddRange(EnvironmentFit.Problems(new EnvironmentFit.Placement(
                $"'{readerBlueprint.Name}@{reader.VersionTag}'",
                reader,
                environment.Name.ToString(),
                version,
                environmentBlueprintVersion,
                [.. group.Select(instance => instance.SlotName).Distinct(StringComparer.Ordinal)])));
        }

        return problems;
    }

    /// <summary>
    /// Refuses a version that drops a slot which is not draining or which still has occupants. It runs before a version
    /// is published at once.
    /// </summary>
    internal static async ValueTask EnsureDroppedSlotsDrainedAsync(
        Environment environment,
        IReadOnlyCollection<string> slotNames,
        IEnvironmentInstanceReader environmentInstances,
        IWorkloadInstanceReader workloadInstances,
        CancellationToken ct)
    {
        var problems = await DroppedSlotProblemsAsync(environment, slotNames, environmentInstances, workloadInstances, ct);

        if (problems.Count > 0)
            throw new OrchestratorDomainException(string.Join(" ", problems));
    }

    /// <summary>
    /// What stops <paramref name="slotNames"/> from dropping the slots of the version in force that it no longer
    /// declares. A slot is stopped when its instance is not draining or torn down, or when it still has occupants.
    /// Empty when nothing stops it.
    /// </summary>
    /// <remarks>
    /// Removing a slot takes two visible actions. First its instance is drained, and that is when what has to move is
    /// reported. Then, once the slot is empty, a version drops it. The same drain plan that an operator reads says
    /// whether the slot is empty, so the refusal and the screen agree.
    /// </remarks>
    internal static async ValueTask<IReadOnlyList<string>> DroppedSlotProblemsAsync(
        Environment environment,
        IReadOnlyCollection<string> slotNames,
        IEnvironmentInstanceReader environmentInstances,
        IWorkloadInstanceReader workloadInstances,
        CancellationToken ct)
    {
        if (environment.LatestPublished is not { } current)
            return [];

        // What the aggregate will declare: an empty list is the single implicit slot.
        var kept = slotNames.Count == 0
            ? new HashSet<string>([SlotDefinition.DefaultSlotName], StringComparer.Ordinal)
            : slotNames.Select(SlotDefinition.NormaliseName).ToHashSet(StringComparer.Ordinal);

        var undrained = new List<string>();
        var occupied = new List<string>();

        foreach (var dropped in current.Slots.Where(slot => !kept.Contains(slot.Name)))
        {
            if (await environmentInstances.GetForSlotAsync(environment.Id, dropped.Name, ct) is
                { State: not SlotState.Draining, Lifecycle: InstanceLifecycle.Pending or InstanceLifecycle.Live })
            {
                undrained.Add($"'{dropped.Name}'");
            }

            var occupants = await SlotDrainPlanning.OccupantsAsync(
                workloadInstances, environment.Id, dropped.Name, ct);

            if (occupants.Count > 0)
                occupied.Add($"'{dropped.Name}' ({occupants.Count} instance{(occupants.Count == 1 ? "" : "s")})");
        }

        List<string> problems = [];

        if (undrained.Count > 0)
        {
            problems.Add(
                $"This version stops declaring {string.Join(", ", undrained)}, which {(undrained.Count == 1 ? "is" : "are")} "
                + "not draining. Drain a slot first — its drain plan says what has to move — and drop it once it is empty.");
        }

        if (occupied.Count > 0)
        {
            problems.Add(
                $"This version stops declaring {string.Join(", ", occupied)}, and something still stands there. A "
                + "slot is dropped once it is empty — its drain plan says what is left and what moving it takes.");
        }

        return problems;
    }

    internal static EnvironmentStage? ToStageOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : ToStage(value);
}
