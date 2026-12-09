using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

internal sealed class EnvironmentInstanceReadStore(OrchestratorDbContext context) : IEnvironmentInstanceReadStore
{
    public async Task<IReadOnlyDictionary<Guid, EnvironmentVersionUseDto>> CountBuiltFromVersionsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default)
    {
        if (versionIds is null or [])
            return new Dictionary<Guid, EnvironmentVersionUseDto>();

        // The environments these versions are of, narrowed in SQL. What a level's deployment that stands was made from is
        // one column, so it is read here.
        var environments = await context.Environments.AsNoTracking()
            .Where(environment => environment.Versions.Any(version => versionIds.Contains(version.Id)))
            .Select(environment => environment.Id)
            .ToListAsync(ct);
        var refs = environments.Select(id => EntityRef.To(DeliveryEntityTypes.Environment, id)).ToList();

        var foundations = await context.FoundationInstances.AsNoTracking()
            .Where(level => refs.Contains(level.EnvironmentRef) && level.Lifecycle != InstanceLifecycle.TornDown)
            .ToListAsync(ct);
        var slots = await context.SlotInstances.AsNoTracking()
            .Where(level => refs.Contains(level.EnvironmentRef) && level.Lifecycle != InstanceLifecycle.TornDown)
            .ToListAsync(ct);

        var builtFoundations = foundations
            .Select(level => level.Deployment?.EnvironmentVersionRef?.Id)
            .OfType<Guid>()
            .ToHashSet();
        var builtSlots = slots
            .Select(level => level.Deployment?.EnvironmentVersionRef?.Id)
            .OfType<Guid>()
            .GroupBy(id => id)
            .ToDictionary(group => group.Key, group => group.Count());

        return versionIds
            .Distinct()
            .Where(id => builtFoundations.Contains(id) || builtSlots.ContainsKey(id))
            .ToDictionary(id => id, id => new EnvironmentVersionUseDto(builtFoundations.Contains(id), builtSlots.GetValueOrDefault(id)));
    }

    public async Task<SlotInstanceModel?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var instance = await Detailed().FirstOrDefaultAsync(item => item.Id == id, ct);
        if (instance is null)
            return null;

        var environments = await EnvironmentsFor([instance], ct);
        return Map(instance, environments);
    }

    public async Task<IReadOnlyDictionary<Guid, SlotInstanceModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var rows = await Detailed().Where(instance => ids.Contains(instance.Id)).ToListAsync(ct);

        if (rows.Count == 0)
            return new Dictionary<Guid, SlotInstanceModel>();

        // One environment lookup for the whole batch, which is the point of batching at all: resolved per row it
        // would be the N+1 this exists to remove, one level further down.
        var environments = await EnvironmentsFor(rows, ct);

        return rows.ToDictionary(instance => instance.Id, instance => Map(instance, environments));
    }

    public async Task<ILookup<Guid, SlotInstanceModel>> GetForEnvironmentsAsync(
        IReadOnlyList<Guid> environmentIds,
        CancellationToken ct = default)
    {
        if (environmentIds is null or [])
        {
            return Array.Empty<(Guid, SlotInstanceModel)>()
                .ToLookup(pair => pair.Item1, pair => pair.Item2);
        }

        var refs = environmentIds
            .Select(id => EntityRef.To(DeliveryEntityTypes.Environment, id))
            .ToList();

        var items = await Detailed()
            .Where(instance => refs.Contains(instance.EnvironmentRef))
            .ToListAsync(ct);

        var environments = await EnvironmentsFor(items, ct);

        return items.ToLookup(instance => instance.EnvironmentRef.Id, instance => Map(instance, environments));
    }

    public async Task<IReadOnlyList<EnvironmentInstanceModel>> ListOutOfDateAsync(
        IReadOnlyList<Guid>? ownerIds = null,
        CancellationToken ct = default)
    {
        var slots = Detailed().Where(instance => instance.Lifecycle == InstanceLifecycle.Live);
        var foundations = Foundations().Where(instance => instance.Lifecycle == InstanceLifecycle.Live);

        if (ownerIds is not null)
        {
            slots = slots.Where(instance => ownerIds.Contains(instance.OwnerId));
            foundations = foundations.Where(instance => ownerIds.Contains(instance.OwnerId));
        }

        var behindSlots = (await slots.ToListAsync(ct)).Where(instance => instance.IsOutOfDate).ToList();
        var behindFoundations = (await foundations.ToListAsync(ct)).Where(instance => instance.IsOutOfDate).ToList();
        var environments = await EnvironmentsFor([.. behindSlots, .. behindFoundations], ct);

        // The foundation first: what every slot of its environment stands on.
        return
        [
            .. behindFoundations.Select(instance => (EnvironmentInstanceModel)Map(instance, environments)),
            .. behindSlots.OrderBy(instance => instance.SlotName).Select(instance => Map(instance, environments))
        ];
    }

    private IQueryable<FoundationInstance> Foundations() =>
        context.FoundationInstances.AsNoTracking()
            .Include(instance => instance.CreatedBy)
            .Include(instance => instance.LastModifiedBy);

    private IQueryable<SlotInstance> Detailed() =>
        context.SlotInstances.AsNoTracking()
            .Include(instance => instance.CreatedBy)
            .Include(instance => instance.LastModifiedBy);

    /// <summary>
    /// The environments behind a page of instances, in one query: the name, because a slot name alone does not say
    /// which environment it is in, and the slots of the version in force, which decide whether a slot is schedulable.
    /// </summary>
    private async Task<Dictionary<Guid, InstanceEnvironment>> EnvironmentsFor(
        IReadOnlyCollection<EnvironmentInstance> instances,
        CancellationToken ct)
    {
        if (instances.Count == 0)
            return [];

        var ids = instances.Select(instance => instance.EnvironmentRef.Id).Distinct().ToList();

        var environments = await context.Environments.AsNoTracking()
            .Include(environment => environment.Versions)
            .Where(environment => ids.Contains(environment.Id))
            .ToListAsync(ct);

        return environments.ToDictionary(
            environment => environment.Id,
            environment => new InstanceEnvironment(
                environment.Name.ToString(),
                environment.EffectiveVersion?.Slots.Select(slot => slot.Name).ToHashSet(StringComparer.Ordinal) ?? []));
    }

    private sealed record InstanceEnvironment(string Name, IReadOnlySet<string> DeclaredSlots);

    private static SlotInstanceModel Map(
        SlotInstance instance,
        IReadOnlyDictionary<Guid, InstanceEnvironment> environments)
    {
        var environment = environments.GetValueOrDefault(instance.EnvironmentRef.Id);
        SlotStatus? slotStatus = environment?.DeclaredSlots.Contains(instance.SlotName) == true ? instance.State : null;

        return Map(instance, environment?.Name ?? instance.EnvironmentRef.Id.ToString(), slotStatus);
    }

    private static SlotInstanceModel Map(
        SlotInstance instance,
        string environmentName,
        SlotStatus? slotStatus) => new(
        instance.Id,
        instance.EnvironmentRef.Id,
        environmentName,
        instance.SlotName,
        instance.Lifecycle,
        Desired(instance),
        Observed(instance),
        [.. instance.Targets.OrderBy(target => target.Key.ToString(), StringComparer.Ordinal).Select(EnvironmentTargetModel.From)],
        instance.TargetBoundAt,
        [.. instance.RealizationOutputs.Select(output => new EnvironmentOutputDto(output.Name, output.Json, output.Sensitive))],
        instance.IsOutOfDate,
        instance.IsLive,
        instance.IsStanding,
        slotStatus,
        instance.IsStanding && slotStatus == SlotStatus.Schedulable,
        instance.DesiredSetAt,
        instance.ObservedAt,
        instance.LastHealthyAt,
        instance.OwnerId,
        ReadStoreMapping.ToAudit(instance),
        ReadStoreMapping.ToDeployment(instance.Deployment),
        ReadStoreMapping.ToDeployments(instance),
        instance.DrainingUntil,
        instance.StateReason,
        instance.StateChangedAt);

    public async Task<IReadOnlyDictionary<Guid, FoundationInstanceModel>> GetFoundationsAsync(
        IReadOnlyList<Guid> environmentIds,
        CancellationToken ct = default)
    {
        if (environmentIds is null or [])
            return new Dictionary<Guid, FoundationInstanceModel>();

        var refs = environmentIds.Select(id => EntityRef.To(DeliveryEntityTypes.Environment, id)).ToList();

        var foundations = await Foundations()
            .Where(instance => refs.Contains(instance.EnvironmentRef))
            .ToListAsync(ct);
        var environments = await EnvironmentsFor(foundations, ct);

        return foundations.ToDictionary(instance => instance.EnvironmentRef.Id, instance => Map(instance, environments));
    }

    private static FoundationInstanceModel Map(
        FoundationInstance instance,
        IReadOnlyDictionary<Guid, InstanceEnvironment> environments) => new(
        instance.Id,
        instance.EnvironmentRef.Id,
        environments.GetValueOrDefault(instance.EnvironmentRef.Id)?.Name ?? instance.EnvironmentRef.Id.ToString(),
        instance.Lifecycle,
        Desired(instance),
        Observed(instance),
        instance.IsOutOfDate,
        instance.IsLive,
        instance.DesiredSetAt,
        instance.ObservedAt,
        instance.LastHealthyAt,
        instance.OwnerId,
        ReadStoreMapping.ToAudit(instance),
        ReadStoreMapping.ToDeployment(instance.Deployment),
        ReadStoreMapping.ToDeployments(instance));

    private static EnvironmentDesiredStateDto Desired(EnvironmentInstance instance) => new(
        instance.Desired.EnvironmentVersionRef.Id,
        instance.Desired.BlueprintVersionRef?.Id,
        instance.Desired.InputsJson);

    private static EnvironmentObservedStateDto Observed(EnvironmentInstance instance) => new(
        instance.Observed.EnvironmentVersionRef?.Id,
        instance.Observed.BlueprintVersionRef?.Id,
        instance.Observed.InputsJson,
        instance.Observed.Health,
        instance.Observed.ReportedBy,
        instance.Observed.IsAbsent);
}
