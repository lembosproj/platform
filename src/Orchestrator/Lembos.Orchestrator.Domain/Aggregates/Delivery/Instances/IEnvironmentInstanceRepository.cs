using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// Reads <see cref="EnvironmentInstance"/> without the means to change it, for a query that has to ask the aggregate
/// itself (ADR008).
/// </summary>
public interface IEnvironmentInstanceReader
{
    /// <summary>A slot instance by its id; null for any other instance, a foundation included.</summary>
    Task<SlotInstance?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>A foundation or slot instance by its id; null for any other instance.</summary>
    Task<EnvironmentInstance?> GetLevelAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The foundations and slots standing on one execution target (built through it, and not torn down), which a
    /// connection to another place would leave behind (ADR011).
    /// </summary>
    Task<IReadOnlyList<EnvironmentInstance>> GetStandingOnAsync(Guid executionTargetId, CancellationToken ct = default);

    /// <summary>The environment's foundation, or null when it has never been realised.</summary>
    Task<FoundationInstance?> GetFoundationAsync(Guid environmentId, CancellationToken ct = default);

    /// <summary>
    /// The instance of one slot, by the key that survives a republish. Null when the slot is declared but has never
    /// been realised.
    /// </summary>
    Task<SlotInstance?> GetForSlotAsync(
        Guid environmentId,
        string slotName,
        CancellationToken ct = default);

    /// <summary>
    /// Every slot instance of an environment, including draining and terminated ones. The caller compares them with the
    /// slots a version declares to decide which need realising and which need draining.
    /// </summary>
    Task<IReadOnlyList<SlotInstance>> GetForEnvironmentAsync(
        Guid environmentId,
        CancellationToken ct = default);

    /// <summary>
    /// Every foundation and slot instance last built from one of <paramref name="blueprintVersionRefs"/>, whatever its
    /// state. A draft's import reads them for the output types its blueprint's earlier versions reported (ADR018).
    /// </summary>
    Task<IReadOnlyList<EnvironmentInstance>> GetObservedAtAsync(
        IReadOnlyCollection<EntityRef> blueprintVersionRefs,
        CancellationToken ct = default);

    /// <summary>Slot instances bound to one execution target: the work list for draining it.</summary>
    Task<IReadOnlyList<SlotInstance>> GetBoundToTargetAsync(
        Guid executionTargetId,
        CancellationToken ct = default);

    /// <summary>
    /// Live foundations and slots that are out of date (<see cref="Instance.IsOutOfDate"/>): the reconciler's
    /// queue.
    /// </summary>
    Task<IReadOnlyList<EnvironmentInstance>> GetOutOfDateAsync(CancellationToken ct = default);

    /// <summary>
    /// Live slot instances that nothing has reported on since <paramref name="staleBefore"/>. Such an instance is
    /// <i>unmonitored</i>, a third state beside healthy and out of date, and only a query like this finds it.
    /// </summary>
    Task<IReadOnlyList<SlotInstance>> GetStaleAsync(
        DateTimeOffset staleBefore,
        CancellationToken ct = default);
}

public interface IEnvironmentInstanceRepository : IRepository<SlotInstance>, IEnvironmentInstanceReader
{
    SlotInstance Add(SlotInstance instance);
    void Update(SlotInstance instance);
    void Add(FoundationInstance foundation);
    void Update(FoundationInstance foundation);
}
