using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// Reads <see cref="WorkloadInstance"/> without the means to change it, for a query that has to ask the aggregate
/// itself (ADR008).
/// </summary>
public interface IWorkloadInstanceReader
{
    Task<WorkloadInstance?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The components and resources standing on one execution target (built through it, and not torn down), which a
    /// connection to another place would leave behind (ADR011).
    /// </summary>
    Task<IReadOnlyList<WorkloadInstance>> GetStandingOnAsync(Guid executionTargetId, CancellationToken ct = default);

    /// <summary>
    /// Every instance last built from one of <paramref name="blueprintVersionRefs"/>, whatever its state. A draft's
    /// import reads them for the output types its blueprint's earlier versions reported (ADR018).
    /// </summary>
    Task<IReadOnlyList<WorkloadInstance>> GetObservedAtAsync(
        IReadOnlyCollection<EntityRef> blueprintVersionRefs,
        CancellationToken ct = default);

    /// <summary>The instance of one building block in one slot, by its natural key.</summary>
    Task<WorkloadInstance?> GetByKeyAsync(
        EntityRef subjectRef,
        Guid environmentId,
        string slotName,
        CancellationToken ct = default);

    /// <summary>
    /// Everything running in one slot instance: the work list when that slot starts draining, and what has to move
    /// before its target can be released.
    /// </summary>
    Task<IReadOnlyList<WorkloadInstance>> GetByEnvironmentInstanceAsync(
        Guid environmentInstanceId,
        CancellationToken ct = default);

    /// <summary>Every instance of one building block, in every environment and slot.</summary>
    Task<IReadOnlyList<WorkloadInstance>> GetBySubjectAsync(EntityRef subjectRef, CancellationToken ct = default);

    Task<IReadOnlyList<WorkloadInstance>> GetByEnvironmentAsync(Guid environmentId, CancellationToken ct = default);

    /// <summary>
    /// Live workload instances that a drift check found changed outside Lembos
    /// (<see cref="WorkloadInstance.HasDrifted"/>): the reconciler's work list.
    /// </summary>
    Task<IReadOnlyList<WorkloadInstance>> GetDriftedAsync(CancellationToken ct = default);

    /// <summary>
    /// Live workload instances that have not been observed since <paramref name="staleBefore"/>. An instance that
    /// nothing has reported on is neither healthy nor drifted. It is unmonitored, and only this query finds it.
    /// </summary>
    Task<IReadOnlyList<WorkloadInstance>> GetStaleAsync(
        DateTimeOffset staleBefore,
        CancellationToken ct = default);

    /// <summary>
    /// The live placements a scheduled drift check is due at (<see cref="WorkloadInstance.DriftCheckDue"/>): those
    /// never checked first, then the longest unchecked.
    /// </summary>
    Task<IReadOnlyList<WorkloadInstance>> GetDueForDriftCheckAsync(
        DateTimeOffset now,
        TimeSpan interval,
        CancellationToken ct = default);
}

public interface IWorkloadInstanceRepository : IRepository<WorkloadInstance>, IWorkloadInstanceReader
{
    WorkloadInstance Add(WorkloadInstance instance);
    void Update(WorkloadInstance instance);
}
