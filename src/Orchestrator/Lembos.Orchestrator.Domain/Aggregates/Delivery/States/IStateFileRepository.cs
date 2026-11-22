using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.States;

/// <summary>Reads <see cref="StateFile"/> for a query that must ask the aggregate itself (ADR008).</summary>
public interface IStateFileReader
{
    Task<StateFile?> GetByAddressAsync(string address, CancellationToken ct = default);
}

public interface IStateFileRepository : IStateFileReader, IRepository<StateFile>
{
    void Add(StateFile file);

    void Update(StateFile file);

    /// <summary>Deletes the state, once what it described is gone.</summary>
    void Remove(StateFile file);
}
