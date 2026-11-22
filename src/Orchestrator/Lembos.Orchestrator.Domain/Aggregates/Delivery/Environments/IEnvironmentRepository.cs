using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// Reads <see cref="Environment"/> for a query that must ask the aggregate itself: placement, walks, impact and drain
/// analysis (ADR008).
/// </summary>
public interface IEnvironmentReader
{
    Task<Environment?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Environment?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);
    Task<IReadOnlyList<Environment>> GetByStageAsync(EnvironmentStage stage, CancellationToken ct = default);
    Task<IReadOnlyList<Environment>> GetByStatusAsync(EnvironmentStatus status, CancellationToken ct = default);

    /// <summary>Every active environment, for the resolver to match placement rules against.</summary>
    /// <remarks>
    /// Not filtered by workload. <c>PlacementRule</c> decides which environments a component may reach, and a filter
    /// here would be a second answer that could disagree with the resolver without anyone seeing it.
    /// </remarks>
    Task<IReadOnlyList<Environment>> GetActiveAsync(CancellationToken ct = default);

    /// <summary>
    /// Environments that are built from a blueprint version, for the check whether it may be withdrawn.
    /// </summary>
    Task<IReadOnlyList<Environment>> GetUsingBlueprintVersionAsync(
        Guid blueprintVersionId,
        CancellationToken ct = default);
}

public interface IEnvironmentRepository : IRepository<Environment>, IEnvironmentReader
{
    Environment Add(Environment environment);
    void Update(Environment environment);
}
