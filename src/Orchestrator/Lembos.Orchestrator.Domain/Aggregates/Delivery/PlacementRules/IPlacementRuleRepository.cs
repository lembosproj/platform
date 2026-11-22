using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;

/// <summary>
/// Reads <see cref="PlacementRule"/> for a query that must ask the aggregate itself: placement, walks, impact and
/// drain analysis (ADR008).
/// </summary>
public interface IPlacementRuleReader
{
    Task<PlacementRule?> GetAsync(Guid id, CancellationToken ct = default);
    Task<PlacementRule?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);

    /// <summary>Every rule that currently takes part in resolution.</summary>
    /// <remarks>
    /// Not filtered. A filter on one selector would be a second implementation of matching, which could disagree with
    /// <see cref="PlacementResolver"/> without anyone seeing it.
    /// </remarks>
    Task<IReadOnlyList<PlacementRule>> GetActiveAsync(CancellationToken ct = default);

    Task<IReadOnlyList<PlacementRule>> GetByStatusAsync(
        PlacementRuleStatus status,
        CancellationToken ct = default);
}

public interface IPlacementRuleRepository : IRepository<PlacementRule>, IPlacementRuleReader
{
    PlacementRule Add(PlacementRule rule);
    void Update(PlacementRule rule);
}
