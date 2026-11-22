using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Delivery;

internal sealed class EnvironmentInstanceRepository(OrchestratorDbContext context) : IEnvironmentInstanceRepository
{
    public IUnitOfWork UnitOfWork => context;

    public SlotInstance Add(SlotInstance instance) =>
        context.SlotInstances.Add(instance).Entity;

    public void Update(SlotInstance instance) => Update(context.SlotInstances, instance);

    public Task<SlotInstance?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.SlotInstances.FirstOrDefaultAsync(instance => instance.Id == id, ct);

    public Task<EnvironmentInstance?> GetLevelAsync(Guid id, CancellationToken ct = default) =>
        context.Instances.OfType<EnvironmentInstance>().FirstOrDefaultAsync(instance => instance.Id == id, ct);

    public void Add(FoundationInstance foundation) => context.FoundationInstances.Add(foundation);

    public void Update(FoundationInstance foundation) => Update(context.FoundationInstances, foundation);

    // An instance added in this save is inserted as it stands. Marked modified, it would be updated where no row is yet.
    private void Update<TInstance>(DbSet<TInstance> instances, TInstance instance)
        where TInstance : EnvironmentInstance
    {
        if (context.Entry(instance).State != EntityState.Added)
            instances.Update(instance);
    }

    public Task<FoundationInstance?> GetFoundationAsync(Guid environmentId, CancellationToken ct = default)
    {
        var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, environmentId);

        return context.FoundationInstances.FirstOrDefaultAsync(instance => instance.EnvironmentRef == environmentRef, ct);
    }

    /// <summary>
    /// The instance of one slot, by the key that survives a republish: the environment and the slot's <i>name</i>.
    /// </summary>
    public Task<SlotInstance?> GetForSlotAsync(
        Guid environmentId,
        string slotName,
        CancellationToken ct = default)
    {
        var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, environmentId);
        var normalized = slotName?.Trim().ToLowerInvariant() ?? string.Empty;

        return context.SlotInstances.FirstOrDefaultAsync(
            instance => instance.EnvironmentRef == environmentRef && instance.SlotName == normalized, ct);
    }

    public async Task<IReadOnlyList<EnvironmentInstance>> GetObservedAtAsync(
        IReadOnlyCollection<EntityRef> blueprintVersionRefs,
        CancellationToken ct = default) =>
        blueprintVersionRefs.Count == 0
            ? []
            : await context.Set<EnvironmentInstance>()
                .Where(instance => blueprintVersionRefs.Contains(instance.Observed.BlueprintVersionRef!))
                .ToListAsync(ct);

    public async Task<IReadOnlyList<SlotInstance>> GetForEnvironmentAsync(
        Guid environmentId,
        CancellationToken ct = default)
    {
        var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, environmentId);

        return await context.SlotInstances
            .Where(instance => instance.EnvironmentRef == environmentRef)
            .OrderBy(instance => instance.SlotName)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EnvironmentInstance>> GetStandingOnAsync(
        Guid executionTargetId,
        CancellationToken ct = default)
    {
        var targetRef = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, executionTargetId);

        // Narrowed by the reference's text in what was deployed or bound, then asked of the aggregate, which alone
        // decides what standing on a target is.
        var pattern = $"%{targetRef}%";
        var candidates = await context.Set<EnvironmentInstance>()
            .FromSql($@"SELECT * FROM ""Instances"" WHERE ""Deployments"" LIKE {pattern} OR ""Targets"" LIKE {pattern}")
            .ToListAsync(ct);

        return [.. candidates.Where(instance => instance.StandsOn(targetRef))];
    }

    public async Task<IReadOnlyList<SlotInstance>> GetBoundToTargetAsync(
        Guid executionTargetId,
        CancellationToken ct = default)
    {
        var targetRef = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, executionTargetId);

        // Narrowed by the reference's text in the bound set's JSON, then asked of the aggregate, which alone decides
        // what a binding is.
        var pattern = $"%{targetRef}%";
        var candidates = await context.SlotInstances
            .FromSql($@"SELECT * FROM ""Instances"" WHERE ""Type"" = 'Slot' AND ""Targets"" LIKE {pattern}")
            .ToListAsync(ct);

        return [.. candidates.Where(instance => instance.IsBoundTo(targetRef)).OrderBy(instance => instance.SlotName)];
    }

    /// <summary>The reconciler's queue.</summary>
    /// <remarks>
    /// Out of date compares two owned values, which the provider cannot translate. So it is filtered in memory, after
    /// narrowing in SQL to live instances.
    /// </remarks>
    public async Task<IReadOnlyList<EnvironmentInstance>> GetOutOfDateAsync(CancellationToken ct = default)
    {
        var live = await context.Set<EnvironmentInstance>()
            .Where(instance => instance.Lifecycle == InstanceLifecycle.Live)
            .ToListAsync(ct);

        return [.. live.Where(instance => instance.IsOutOfDate).OrderBy(instance => instance is SlotInstance slot ? slot.SlotName : string.Empty)];
    }

    /// <summary>
    /// Live slot instances that nothing has reported on since the cutoff. Such an instance is <i>unmonitored</i>, a
    /// third state beside healthy and out of date, and only this query finds it.
    /// </summary>
    public async Task<IReadOnlyList<SlotInstance>> GetStaleAsync(
        DateTimeOffset staleBefore,
        CancellationToken ct = default) =>
        await context.SlotInstances
            .Where(instance => instance.Lifecycle == InstanceLifecycle.Live
                && (instance.ObservedAt == null || instance.ObservedAt < staleBefore))
            .OrderBy(instance => instance.ObservedAt)
            .ToListAsync(ct);
}
