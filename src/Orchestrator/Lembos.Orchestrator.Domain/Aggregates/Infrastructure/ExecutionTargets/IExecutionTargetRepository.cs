using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>Reads <see cref="ExecutionTarget"/> without the means to change it.</summary>
/// <remarks>
/// A query takes this when it must ask the aggregate itself and not a projection (ADR008). Writes stay on
/// <see cref="IExecutionTargetRepository"/>, which extends this.
/// </remarks>
public interface IExecutionTargetReader
{
    Task<ExecutionTarget?> GetAsync(Guid id, CancellationToken ct = default);
    Task<ExecutionTarget?> GetByNameAsync(string name, CancellationToken ct = default);
    Task<IReadOnlyList<ExecutionTarget>> GetByStatusAsync(ExecutionTargetStatus status, CancellationToken ct = default);

    /// <summary>
    /// The targets that authenticate with <paramref name="credentialId"/>, decommissioned ones included, so that a
    /// change to the credential can be checked against each.
    /// </summary>
    Task<IReadOnlyList<ExecutionTarget>> GetNamingCredentialAsync(Guid credentialId, CancellationToken ct = default);

    /// <summary>
    /// The target of one type that something generated in one environment through one parent, for one slot or at the
    /// foundation (a null slot). There is at most one per generator, so a rebuilt level finds its target by this key
    /// and does not make a second. With no <paramref name="generatedBy"/>, it returns the environment's first, from any
    /// generator.
    /// </summary>
    Task<ExecutionTarget?> GetGeneratedAsync(
        EntityRef? generatedBy,
        Guid environmentId,
        string? slotName,
        ExecutionTargetType type,
        Guid parentId,
        CancellationToken ct = default);

    Task<IReadOnlyList<ExecutionTarget>> GetGeneratedForEnvironmentAsync(
        Guid environmentId,
        CancellationToken ct = default);

    /// <summary>Every target reached by exchanging the credential of <paramref name="parentId"/>.</summary>
    Task<IReadOnlyList<ExecutionTarget>> GetGeneratedThroughAsync(Guid parentId, CancellationToken ct = default);
}

public interface IExecutionTargetRepository : IRepository<ExecutionTarget>, IExecutionTargetReader
{
    ExecutionTarget Add(ExecutionTarget target);
    void Update(ExecutionTarget target);

    /// <summary>Deletes a generated target. Registered targets are decommissioned, never removed.</summary>
    void Remove(ExecutionTarget target);
}
