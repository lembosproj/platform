using GreenDonut.Data;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

internal sealed class WorkloadInstanceReadStore(OrchestratorDbContext context) : IWorkloadInstanceReadStore
{
    public async Task<WorkloadInstanceModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await MapOneAsync(await Detailed().FirstOrDefaultAsync(instance => instance.Id == id, ct), ct);

    public async Task<PagedResult<WorkloadInstanceModel>> ListAsync(
        ListWorkloadInstancesQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = await FilteredAsync(query, ct);

        var total = await source.CountAsync(ct);

        // A subject's environments together, then each environment's slots: one row per subject per environment
        // and slot is what an instance is, so a list ordered by slot alone interleaved every subject placed there
        // and read as the same instance repeated.
        var rows = await source
            .OrderBy(instance => instance.Type)
            .ThenBy(instance => instance.SubjectRef)
            .ThenBy(instance => instance.EnvironmentRef)
            .ThenBy(instance => instance.SlotName)
            .ThenBy(instance => instance.Id)
            .Skip(skip).Take(pageSize)
            .ToListAsync(ct);

        // Drift filters the page rather than the query: HasDrifted is the value objects' own comparison, and
        // reimplementing it as SQL would be a second definition of drift that could disagree.
        var slots = await DeclaredSlotsForAsync(rows, ct);
        var items = rows
            .Where(instance => query.DriftedOnly != true || instance.HasDrifted)
            .Select(entity => Map(entity, slots)!)
            .ToList();

        return new PagedResult<WorkloadInstanceModel>(items, page, pageSize, total);
    }

    public async Task<Page<WorkloadInstanceModel>> ListPageAsync(
        ListWorkloadInstancesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        // The order holds references, which are stored as one converted column each and have no cursor form. So the
        // keys alone are read and paged in memory, in the offset list's order, and then the page's rows whole.
        var keys = await (await FilteredAsync(filter, ct))
            .Select(instance => new
            {
                instance.Id,
                instance.Type,
                instance.SubjectRef,
                instance.EnvironmentRef,
                instance.SlotName
            })
            .ToListAsync(ct);
        var page = keys
            .Select(key => new InstanceKey(
                key.Type.ToString(), key.SubjectRef.ToString(), key.EnvironmentRef.ToString(), key.SlotName, key.Id))
            .ToKeysetPage(key => key, InstanceKey.Order, paging);

        var ids = page.Items.Select(key => key.Id).ToList();
        var rows = await Detailed().Where(instance => ids.Contains(instance.Id)).ToListAsync(ct);
        var slots = await DeclaredSlotsForAsync(rows, ct);
        var byId = rows.ToDictionary(instance => instance.Id);

        // Drift filters the page, as in the offset list.
        return page.MapItems(paging, key =>
            byId.GetValueOrDefault(key.Id) is { } instance && (filter.DriftedOnly != true || instance.HasDrifted)
                ? Map(instance, slots)
                : null);
    }

    private sealed record InstanceKey(string Type, string Subject, string Environment, string? Slot, Guid Id)
    {
        /// <summary>The offset list's order, compared by character code.</summary>
        public static readonly IComparer<InstanceKey> Order = Comparer<InstanceKey>.Create((left, right) =>
            string.CompareOrdinal(left.Type, right.Type) is var byType and not 0 ? byType
            : string.CompareOrdinal(left.Subject, right.Subject) is var bySubject and not 0 ? bySubject
            : string.CompareOrdinal(left.Environment, right.Environment) is var byEnvironment and not 0 ? byEnvironment
            : string.CompareOrdinal(left.Slot, right.Slot) is var bySlot and not 0 ? bySlot
            : left.Id.CompareTo(right.Id));
    }

    /// <summary>The instances <paramref name="query"/> asks for, in no order yet.</summary>
    private async Task<IQueryable<WorkloadInstance>> FilteredAsync(
        ListWorkloadInstancesQuery query,
        CancellationToken ct)
    {
        var source = Detailed();

        if (Enum.TryParse<InstanceType>(query.Type, ignoreCase: true, out var type))
            source = source.Where(instance => instance.Type == type);
        if (Enum.TryParse<InstanceLifecycle>(query.Lifecycle, ignoreCase: true, out var lifecycle))
            source = source.Where(instance => instance.Lifecycle == lifecycle);
        if (Enum.TryParse<HealthStatus>(query.Health, ignoreCase: true, out var health))
            source = source.Where(instance => instance.Observed.Health == health);
        if (query.EnvironmentId is { } environmentId)
        {
            var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, environmentId);
            source = source.Where(instance => instance.EnvironmentRef == environmentRef);
        }
        if (!string.IsNullOrWhiteSpace(query.SlotName))
        {
            var slotName = query.SlotName.Trim().ToLowerInvariant();
            source = source.Where(instance => instance.SlotName == slotName);
        }
        // What tells instances apart in a list: what is placed (in one environment's list), or where (in one
        // subject's). Names are value objects stored whole, so they are matched here and the instances by the
        // references found.
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            bool Named(object name) => name.ToString()!.Contains(term, StringComparison.OrdinalIgnoreCase);

            var environments = (await context.Environments.AsNoTracking().ToListAsync(ct))
                .Where(environment => Named(environment.Name))
                .Select(environment => EntityRef.To(DeliveryEntityTypes.Environment, environment.Id))
                .ToList();
            var subjects = (await context.Components.AsNoTracking().ToListAsync(ct))
                .Where(component => Named(component.Name))
                .Select(component => EntityRef.To(CatalogEntityTypes.Component, component.Id))
                .Concat((await context.Resources.AsNoTracking().ToListAsync(ct))
                    .Where(resource => Named(resource.Name))
                    .Select(resource => EntityRef.To(CatalogEntityTypes.Resource, resource.Id)))
                .ToList();
            var slot = term.ToLowerInvariant();

            source = source.Where(instance =>
                (instance.SlotName != null && instance.SlotName.Contains(slot))
                || environments.Contains(instance.EnvironmentRef)
                || subjects.Contains(instance.SubjectRef));
        }
        if (query.SubjectId is { } subjectId)
        {
            // Compared whole, like EnvironmentRef above, because an EntityRef is stored as one converted
            // string column — the provider cannot see through the converter to a .Id, and asking it to threw
            // at translation time rather than returning nothing. That is why every delivery tab on a
            // component page reported an unexpected error: the filter this list is always called with could
            // not be expressed at all.
            //
            // Both kinds are offered because the caller does not say which it holds. A subject is a component
            // or a resource, and an id belongs to exactly one of them, so the disjunction matches the same
            // single row that .Id would have.
            var componentRef = EntityRef.To(CatalogEntityTypes.Component, subjectId);
            var resourceRef = EntityRef.To(CatalogEntityTypes.Resource, subjectId);

            source = source.Where(instance =>
                instance.SubjectRef == componentRef || instance.SubjectRef == resourceRef);
        }

        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(instance => owners.Contains(instance.OwnerId));

        return source;
    }

    public async Task<IReadOnlyList<WorkloadInstanceModel>> ListDriftedAsync(
        IReadOnlyList<Guid>? ownerIds = null,
        CancellationToken ct = default)
    {
        var live = await OwnedBy(Detailed(), ownerIds)
            .Where(instance => instance.Lifecycle == InstanceLifecycle.Live)
            .ToListAsync(ct);
        var slots = await DeclaredSlotsForAsync(live, ct);

        return
        [
            .. live
                .Where(instance => instance.HasDrifted)
                .OrderBy(instance => instance.ObservedAt)
                .Select(entity => Map(entity, slots)!)
        ];
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountRunningSpecVersionsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default)
    {
        if (versionIds is null or [])
            return new Dictionary<Guid, int>();

        // The subjects whose specs hold these versions, narrowed in SQL. What a placement's deployment that stands ran is
        // one column, so it is read here.
        var subjects = await context.InstanceSpecs.AsNoTracking()
            .Where(spec => spec.Versions.Any(version => versionIds.Contains(version.Id)))
            .Select(spec => spec.SubjectRef)
            .ToListAsync(ct);

        var placed = await context.WorkloadInstances.AsNoTracking()
            .Where(instance => subjects.Contains(instance.SubjectRef) && instance.Lifecycle != InstanceLifecycle.Terminated)
            .ToListAsync(ct);

        return placed
            .Select(instance => instance.Deployment?.SpecVersionRef?.Id)
            .OfType<Guid>()
            .Where(versionIds.Contains)
            .GroupBy(id => id)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    public async Task<IReadOnlyList<WorkloadInstanceModel>> ListRunningAsync(Guid artifactId, CancellationToken ct = default)
    {
        if (await context.Artifacts.AsNoTracking()
                .Where(artifact => artifact.Id == artifactId)
                .Select(artifact => artifact.ComponentRef)
                .FirstOrDefaultAsync(ct) is not { } component)
        {
            return [];
        }

        // What stands is the instance's deployment, kept as one column: narrowed to the component in SQL, then read here.
        var placed = await Detailed()
            .Where(instance => instance.SubjectRef == component && instance.Lifecycle != InstanceLifecycle.Terminated)
            .ToListAsync(ct);
        var running = placed.Where(instance => instance.Deployment?.ArtifactRef?.Id == artifactId).ToList();
        var slots = await DeclaredSlotsForAsync(running, ct);

        return [.. running.OrderBy(instance => instance.SlotName, StringComparer.Ordinal).Select(entity => Map(entity, slots)!)];
    }

    public async Task<IReadOnlyList<WorkloadInstanceModel>> ListInDrainingSlotsAsync(
        IReadOnlyList<Guid>? ownerIds = null,
        CancellationToken ct = default)
    {
        var draining = (await context.SlotInstances.AsNoTracking()
                .Where(slot => slot.State == SlotState.Draining
                               && slot.Lifecycle != InstanceLifecycle.Terminated)
                .ToListAsync(ct))
            .ToDictionary(slot => (slot.EnvironmentRef.Id, slot.SlotName));

        if (draining.Count == 0)
            return [];

        var environmentRefs = draining.Keys
            .Select(key => EntityRef.To(DeliveryEntityTypes.Environment, key.Id))
            .Distinct()
            .ToList();

        var candidates = await OwnedBy(Detailed(), ownerIds)
            .Where(instance => environmentRefs.Contains(instance.EnvironmentRef)
                && instance.Lifecycle != InstanceLifecycle.Terminated)
            .ToListAsync(ct);

        return
        [
            .. candidates
                .Select(instance => Map(instance, draining)!)
                .Where(model => model.MustLeave)
                .OrderBy(model => model.SlotDrainingUntil ?? DateTimeOffset.MaxValue)
                .ThenBy(model => model.EnvironmentId)
                .ThenBy(model => model.SlotName, StringComparer.Ordinal)
                .ThenBy(model => model.SubjectType, StringComparer.Ordinal)
                .ThenBy(model => model.SubjectId)
        ];
    }

    public async Task<IReadOnlyDictionary<Guid, WorkloadInstanceModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var instances = await Detailed().Where(instance => ids.Contains(instance.Id)).ToListAsync(ct);
        var slots = await DeclaredSlotsForAsync(instances, ct);
        return instances.ToDictionary(instance => instance.Id, instance => Map(instance, slots)!);
    }

    private static IQueryable<WorkloadInstance> OwnedBy(IQueryable<WorkloadInstance> source, IReadOnlyList<Guid>? ownerIds) =>
        ownerIds is null ? source : source.Where(instance => ownerIds.Contains(instance.OwnerId));

    private async Task<WorkloadInstanceModel?> MapOneAsync(WorkloadInstance? instance, CancellationToken ct) =>
        instance is null ? null : Map(instance, await DeclaredSlotsForAsync([instance], ct));

    /// <summary>
    /// The instance of the slot each placement is in, which says whether the placement has to leave. One read for a
    /// whole result, not one per row.
    /// </summary>
    private async Task<IReadOnlyDictionary<(Guid EnvironmentId, string SlotName), SlotInstance>> DeclaredSlotsForAsync(
        IReadOnlyCollection<WorkloadInstance> instances,
        CancellationToken ct)
    {
        if (instances.Count == 0)
            return new Dictionary<(Guid, string), SlotInstance>();

        var refs = instances.Select(instance => instance.EnvironmentRef).Distinct().ToList();

        return (await context.SlotInstances.AsNoTracking()
                .Where(slot => refs.Contains(slot.EnvironmentRef))
                .ToListAsync(ct))
            .ToDictionary(slot => (slot.EnvironmentRef.Id, slot.SlotName));
    }

    private IQueryable<WorkloadInstance> Detailed() =>
        context.WorkloadInstances.AsNoTracking()
            .Include(instance => instance.CreatedBy)
            .Include(instance => instance.LastModifiedBy);

    private static WorkloadInstanceModel? Map(
        WorkloadInstance? instance,
        IReadOnlyDictionary<(Guid EnvironmentId, string SlotName), SlotInstance> slots)
    {
        if (instance is null)
            return null;

        var slot = slots.GetValueOrDefault((instance.EnvironmentRef.Id, instance.SlotName));

        var desired = new DesiredStateDto(
            instance.Desired.BlueprintVersionRef.Id,
            instance.Desired.InputsJson,
            instance.Desired.ArtifactRef?.Id,
            instance.Desired.InstanceSpecVersionRef?.Id,
            instance.Desired.EnvironmentVersionRef?.Id);
        var observed = new ObservedStateDto(
            instance.Observed.Health.ToString(),
            instance.Observed.InputsJson,
            instance.Observed.BlueprintVersionRef?.Id,
            instance.Observed.ArtifactRef?.Id,
            instance.Observed.ReportedBy);

        // Leaving already is not "must leave": the owner has acted, and the drain plan says so on its own.
        var mustLeave = slot is { State: SlotState.Draining }
            && instance.Lifecycle is not (InstanceLifecycle.Terminating or InstanceLifecycle.Terminated);
        var overdue = mustLeave && slot?.DrainingUntil is { } deadline && deadline <= DateTimeOffset.UtcNow;

        var deployment = ReadStoreMapping.ToDeployment(instance.Deployment);
        var deployments = ReadStoreMapping.ToDeployments(instance);
        IReadOnlyList<InstanceAddressDto> addresses =
            [.. (instance.Deployment?.Addresses() ?? []).Select(address => new InstanceAddressDto(address.Name, address.Url))];

        return instance switch
        {
            ComponentInstance => new ComponentInstanceModel(
                instance.Id,
                instance.SubjectRef.Type,
                instance.SubjectRef.Id,
                instance.EnvironmentRef.Id,
                instance.SlotName,
                instance.Lifecycle,
                desired,
                observed,
                instance.HasDrifted,
                instance.AwaitingFirstObservation,
                instance.IsHealthy,
                instance.DesiredSetAt,
                instance.ObservedAt,
                instance.LastHealthyAt,
                instance.OwnerId,
                ReadStoreMapping.ToAudit(instance),
                deployment,
                deployments,
                slot?.State.ToString(),
                slot?.DrainingUntil,
                mustLeave,
                overdue,
                instance.IsOutOfDate)
            { Addresses = addresses },
            _ => new ResourceInstanceModel(
                instance.Id,
                instance.SubjectRef.Type,
                instance.SubjectRef.Id,
                instance.EnvironmentRef.Id,
                instance.SlotName,
                instance.Lifecycle,
                desired,
                observed,
                instance.HasDrifted,
                instance.AwaitingFirstObservation,
                instance.IsHealthy,
                instance.DesiredSetAt,
                instance.ObservedAt,
                instance.LastHealthyAt,
                instance.OwnerId,
                ReadStoreMapping.ToAudit(instance),
                deployment,
                deployments,
                slot?.State.ToString(),
                slot?.DrainingUntil,
                mustLeave,
                overdue,
                instance.IsOutOfDate)
            { Addresses = addresses }
        };
    }
}
