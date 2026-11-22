using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

// ── Read models ──

/// <summary>One instance a version's effective intent says should exist.</summary>
/// <param name="Exists">
/// Whether it is already placed. This is the difference between "this is the plan" and "this is what changes". It is
/// also where the row <c>admitted and never placed</c> comes from.
/// </param>
public sealed record PlannedInstanceDto(
    Guid EnvironmentId,
    string EnvironmentName,
    string SlotName,
    bool Exists,
    Guid BlueprintVersionId);

public sealed record RefusedEnvironmentDto(
    Guid EnvironmentId,
    string EnvironmentName,
    Guid? GoverningRuleId,
    string? GoverningRuleName,
    bool NoRuleMatched);

public sealed record ClampedEnvironmentDto(
    Guid EnvironmentId,
    string EnvironmentName,
    Guid GoverningRuleId,
    string GoverningRuleName,
    int ClampedAway);

/// <summary>An instance the plan wants and cannot create on its own, with the reason.</summary>
public sealed record UnresolvableInstanceDto(
    Guid EnvironmentId,
    string EnvironmentName,
    string SlotName,
    string Reason);

/// <summary>
/// An instance the version asks for in a slot its environment is draining: wanted, and being emptied.
/// </summary>
/// <param name="WorkloadInstanceId">The instance standing there, or null when there is none.</param>
/// <param name="HasOtherSlot">
/// Whether the version also names another slot of the same environment that is not draining. This is the difference
/// between "this instance simply goes" and "the spec has to pick somewhere else".
/// </param>
public sealed record DrainingInstanceDto(
    Guid EnvironmentId,
    string EnvironmentName,
    string SlotName,
    Guid? WorkloadInstanceId,
    bool HasOtherSlot);

/// <summary>An instance that exists and the current intent no longer asks for.</summary>
/// <remarks>
/// It is reported and never acted on. A resolver that creates what the intent names could, by the same logic, remove
/// what the intent stops naming. That removal must not be automatic. For a resource it is a database with data in it.
/// For a component it is a running workload that somebody may still depend on. <see cref="RetentionPolicy"/> exists
/// to govern the removal when it is made, and nothing here makes it.
/// </remarks>
public sealed record OrphanedInstanceDto(
    Guid WorkloadInstanceId,
    Guid EnvironmentId,
    string EnvironmentName,
    string SlotName,
    bool IsDeletionProtected);

/// <param name="Unbuilt">
/// Instances the version asks for in slots that the environment declares and has not built yet. Nothing can be placed
/// there now. A release made in the meantime lays them out and waits for the environment's provision to build them.
/// </param>
public sealed record DeliveryPlanDto(
    Guid? InstanceSpecVersionId,
    string? VersionTag,
    bool HasIntent,
    IReadOnlyList<PlannedInstanceDto> Wanted,
    IReadOnlyList<RefusedEnvironmentDto> Refused,
    IReadOnlyList<ClampedEnvironmentDto> Clamped,
    IReadOnlyList<UnresolvableInstanceDto> Unresolvable,
    IReadOnlyList<OrphanedInstanceDto> Orphaned,
    IReadOnlyList<DrainingInstanceDto> Draining,
    IReadOnlyList<PlannedInstanceDto> Unbuilt);

// ── Shared assembly ──

/// <summary>
/// Builds a plan for a subject's effective spec version, and the rows a reader needs around it.
/// </summary>
/// <remarks>
/// The query that previews a plan and the command that applies one share it, for the same reason that they share the
/// workload context. Two assemblies of the same plan could disagree, and the disagreement would show up as a preview
/// that promises something the apply does not do.
/// </remarks>
internal static class DeliveryPlanResolver
{
    internal static async ValueTask<DeliveryPlanDto> BuildAsync(
        Guid subjectId,
        string subjectType,
        IInstanceSpecReader specs,
        IComponentReader components,
        IResourceReader resources,
        ISoftwareSystemReader systems,
        IBlueprintReader blueprints,
        IEnvironmentReader environments,
        IEnvironmentInstanceReader environmentInstances,
        IPlacementRuleReader rules,
        IWorkloadInstanceReader workloadInstances,
        CancellationToken ct,
        Guid? versionId = null)
    {
        var spec = await specs.GetBySubjectIdAsync(subjectId, ct)
            ?? throw new NotFoundException("Instance Spec", subjectId);

        // The effective version, because a plan describes what anything deploying now would do — or the one named,
        // where a release walks the version it pinned (ADR015). A draft states an intention nobody has committed to.
        var version = versionId is { } id ? spec.FindVersion(id) : spec.EffectiveVersion;

        var subjectRef = EntityRef.To(subjectType, subjectId);
        var placed = await workloadInstances.GetBySubjectAsync(subjectRef, ct);

        if (version is null)
            return Empty(null, null, false, placed, []);

        var workload = await PlacementContexts.BuildWorkloadAsync(
            subjectType, subjectId, components, resources, systems, blueprints, ct);

        var names = new Dictionary<Guid, string>();
        var candidates = new List<EnvironmentCandidate>();

        foreach (var environment in await environments.GetActiveAsync(ct))
        {
            var candidate = await PlacementContexts.BuildCandidateAsync(
                environment, environmentInstances, ct);

            if (candidate is null)
                continue;

            names[environment.Id] = environment.Name.ToString();
            candidates.Add(candidate);
        }

        var plan = DeliveryResolver.Resolve(
            version, workload, candidates, await rules.GetActiveAsync(ct));

        string Name(EntityRef environmentRef) =>
            names.GetValueOrDefault(environmentRef.Id, string.Empty);

        var wanted = new List<PlannedInstanceDto>();

        // What the resolver cannot place: a slot the version names that the environment no longer declares.
        var unresolvable = plan.Unresolvable
            .Select(instance => new UnresolvableInstanceDto(
                instance.EnvironmentRef.Id, Name(instance.EnvironmentRef), instance.SlotName, instance.Reason))
            .ToList();

        foreach (var instance in plan.Wanted)
        {
            var existing = placed.FirstOrDefault(candidate =>
                candidate.EnvironmentRef == instance.EnvironmentRef
                && string.Equals(candidate.SlotName, instance.SlotName, StringComparison.Ordinal));

            wanted.Add(new PlannedInstanceDto(
                instance.EnvironmentRef.Id,
                Name(instance.EnvironmentRef),
                instance.SlotName,
                existing is not null,
                instance.BlueprintVersionRef.Id));
        }

        return new DeliveryPlanDto(
            version.Id,
            version.VersionTag,
            version.Intent is not null,
            wanted,
            [.. plan.Refused.Select(refused => new RefusedEnvironmentDto(
                refused.EnvironmentRef.Id, Name(refused.EnvironmentRef),
                refused.GoverningRuleId, refused.GoverningRuleName, refused.NoRuleMatched))],
            [.. plan.Clamped.Select(clamped => new ClampedEnvironmentDto(
                clamped.EnvironmentRef.Id, Name(clamped.EnvironmentRef),
                clamped.GoverningRuleId, clamped.GoverningRuleName, clamped.ClampedAway))],
            unresolvable,
            [.. Orphans(version, plan, placed, Name)],
            [.. plan.Draining.Select(draining => new DrainingInstanceDto(
                draining.EnvironmentRef.Id,
                Name(draining.EnvironmentRef),
                draining.SlotName,
                Standing(placed, draining.EnvironmentRef, draining.SlotName)?.Id,
                NamesAnotherSlot(version, candidates, draining)))],
            [.. plan.Unbuilt.Select(instance => new PlannedInstanceDto(
                instance.EnvironmentRef.Id,
                Name(instance.EnvironmentRef),
                instance.SlotName,
                Standing(placed, instance.EnvironmentRef, instance.SlotName) is not null,
                instance.BlueprintVersionRef.Id))]);
    }

    /// <summary>
    /// Whether the version names a slot of the same environment that is not draining. If so, the instance in the
    /// draining slot can simply go, and the spec does not have to choose somewhere new.
    /// </summary>
    private static bool NamesAnotherSlot(
        InstanceSpecVersion version,
        IReadOnlyList<EnvironmentCandidate> candidates,
        DrainingDestination draining)
    {
        var candidate = candidates.FirstOrDefault(candidate => candidate.EnvironmentRef == draining.EnvironmentRef);
        var slots = candidate?.Slots ?? [];

        return (version.Intent?.EntryFor(draining.EnvironmentRef)?.SlotNames ?? [])
            .Select(SlotDefinition.NormaliseName)
            .Any(name => name != draining.SlotName
                && slots.Any(slot => slot.Name == name && candidate?.DrainingSlots.Contains(name) != true));
    }

    private static WorkloadInstance? Standing(
        IReadOnlyList<WorkloadInstance> placed,
        EntityRef environmentRef,
        string slotName) =>
        placed.FirstOrDefault(existing =>
            existing.EnvironmentRef == environmentRef
            && string.Equals(existing.SlotName, slotName, StringComparison.Ordinal)
            && existing.Lifecycle is not (InstanceLifecycle.Terminating or InstanceLifecycle.Terminated));

    private static IEnumerable<OrphanedInstanceDto> Orphans(
        InstanceSpecVersion version,
        DeliveryPlan plan,
        IReadOnlyList<WorkloadInstance> placed,
        Func<EntityRef, string> name) =>
        placed
            .Where(existing => existing.Lifecycle
                is not (InstanceLifecycle.Terminating or InstanceLifecycle.Terminated))
            .Where(existing => !plan.Wanted.Any(wanted =>
                wanted.EnvironmentRef == existing.EnvironmentRef
                && string.Equals(wanted.SlotName, existing.SlotName, StringComparison.Ordinal)))
            // Still named by the version, in a slot being emptied: reported as draining, not orphaned.
            .Where(existing => !plan.Draining.Any(draining =>
                draining.EnvironmentRef == existing.EnvironmentRef
                && string.Equals(draining.SlotName, existing.SlotName, StringComparison.Ordinal)))
            .Select(existing => new OrphanedInstanceDto(
                existing.Id,
                existing.EnvironmentRef.Id,
                name(existing.EnvironmentRef),
                existing.SlotName,
                version.Retention?.DeletionProtected ?? false));

    private static DeliveryPlanDto Empty(
        Guid? versionId,
        string? versionTag,
        bool hasIntent,
        IReadOnlyList<WorkloadInstance> placed,
        IReadOnlyList<OrphanedInstanceDto> orphaned) =>
        new(versionId, versionTag, hasIntent, [], [], [], [], orphaned, [], []);
}
