using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Delivery;

internal sealed class WorkloadInstanceRepository(OrchestratorDbContext context) : IWorkloadInstanceRepository
{
    public IUnitOfWork UnitOfWork => context;

    public WorkloadInstance Add(WorkloadInstance instance) => context.WorkloadInstances.Add(instance).Entity;

    // An instance added in this save is inserted as it stands. Marked modified, it would be updated where no row is yet.
    public void Update(WorkloadInstance instance)
    {
        if (context.Entry(instance).State != EntityState.Added)
            context.WorkloadInstances.Update(instance);
    }

    public Task<WorkloadInstance?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.WorkloadInstances.FirstOrDefaultAsync(instance => instance.Id == id, ct);

    public async Task<IReadOnlyList<WorkloadInstance>> GetStandingOnAsync(
        Guid executionTargetId,
        CancellationToken ct = default)
    {
        var targetRef = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, executionTargetId);

        // Narrowed by the reference's text in what was deployed, then asked of the aggregate, which alone decides what
        // standing on a target is.
        var pattern = $"%{targetRef}%";
        var candidates = await context.WorkloadInstances
            .FromSql($@"SELECT * FROM ""Instances"" WHERE ""Deployments"" LIKE {pattern}")
            .ToListAsync(ct);

        return [.. candidates.Where(instance => instance.StandsOn(targetRef))];
    }

    public Task<WorkloadInstance?> GetByKeyAsync(
        EntityRef subjectRef,
        Guid environmentId,
        string slotName,
        CancellationToken ct = default)
    {
        var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, environmentId);

        return context.WorkloadInstances.FirstOrDefaultAsync(
            instance => instance.SubjectRef == subjectRef
                && instance.EnvironmentRef == environmentRef
                && instance.SlotName == slotName, ct);
    }

    public async Task<IReadOnlyList<WorkloadInstance>> GetObservedAtAsync(
        IReadOnlyCollection<EntityRef> blueprintVersionRefs,
        CancellationToken ct = default) =>
        blueprintVersionRefs.Count == 0
            ? []
            : await context.WorkloadInstances
                .Where(instance => blueprintVersionRefs.Contains(instance.Observed.BlueprintVersionRef!))
                .ToListAsync(ct);

    public async Task<IReadOnlyList<WorkloadInstance>> GetBySubjectAsync(
        EntityRef subjectRef,
        CancellationToken ct = default) =>
        await context.WorkloadInstances
            .Where(instance => instance.SubjectRef == subjectRef)
            .OrderBy(instance => instance.SlotName)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<WorkloadInstance>> GetByEnvironmentAsync(
        Guid environmentId,
        CancellationToken ct = default)
    {
        var environmentRef = EntityRef.To(DeliveryEntityTypes.Environment, environmentId);

        return await context.WorkloadInstances
            .Where(instance => instance.EnvironmentRef == environmentRef)
            .OrderBy(instance => instance.SlotName)
            .ToListAsync(ct);
    }

    /// <summary>The reconciliation work list.</summary>
    /// <remarks>
    /// Narrowed to live workload instances in SQL. Drift is then the value objects' own <c>Observed != Desired</c>,
    /// never a second definition in SQL.
    /// </remarks>
    public async Task<IReadOnlyList<WorkloadInstance>> GetDriftedAsync(CancellationToken ct = default)
    {
        var live = await context.WorkloadInstances
            .Where(instance => instance.Lifecycle == InstanceLifecycle.Live)
            .ToListAsync(ct);

        return [.. live.Where(instance => instance.HasDrifted).OrderBy(instance => instance.ObservedAt)];
    }

    /// <remarks>
    /// Narrowed to live placements in SQL. The time of the latest check is in the finding the aggregate keeps, so the
    /// aggregate says which are due.
    /// </remarks>
    public async Task<IReadOnlyList<WorkloadInstance>> GetDueForDriftCheckAsync(
        DateTimeOffset now,
        TimeSpan interval,
        CancellationToken ct = default)
    {
        var live = await context.WorkloadInstances
            .Where(instance => instance.Lifecycle == InstanceLifecycle.Live)
            .ToListAsync(ct);

        return
        [
            .. live.Where(instance => instance.DriftCheckDue(now, interval))
                .OrderBy(instance => instance.DriftFinding?.CheckedAt ?? DateTimeOffset.MinValue)
        ];
    }

    /// <summary>Live workload instances that nothing has reported on since the cutoff, or ever.</summary>
    public async Task<IReadOnlyList<WorkloadInstance>> GetStaleAsync(
        DateTimeOffset staleBefore,
        CancellationToken ct = default) =>
        await context.WorkloadInstances
            .Where(instance => instance.Lifecycle == InstanceLifecycle.Live
                && (instance.ObservedAt == null || instance.ObservedAt < staleBefore))
            .OrderBy(instance => instance.ObservedAt)
            .ToListAsync(ct);

    /// <summary>
    /// Every workload instance in one environment instance: the work list when it starts draining, and what has to
    /// move before its target can be released.
    /// </summary>
    public async Task<IReadOnlyList<WorkloadInstance>> GetByEnvironmentInstanceAsync(
        Guid environmentInstanceId,
        CancellationToken ct = default) =>
        await context.WorkloadInstances
            .Where(instance => instance.EnvironmentInstanceId == environmentInstanceId)
            .OrderBy(instance => instance.SubjectRef)
            .ToListAsync(ct);
}
