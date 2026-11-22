using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Delivery;

internal sealed class PlacementRuleRepository(OrchestratorDbContext context) : IPlacementRuleRepository
{
    public IUnitOfWork UnitOfWork => context;

    public PlacementRule Add(PlacementRule rule) => context.PlacementRules.Add(rule).Entity;

    public void Update(PlacementRule rule) => context.PlacementRules.Update(rule);

    public Task<PlacementRule?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.PlacementRules.FirstOrDefaultAsync(rule => rule.Id == id, ct);

    public Task<PlacementRule?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.PlacementRules.FirstOrDefaultAsync(
            rule => rule.Name.Namespace == name.Namespace && rule.Name.Name == name.Name, ct);

    /// <summary>
    /// Every rule that takes part in resolution, ordered by priority and name so the set is stable. The resolver
    /// decides final precedence, comparing specificity first.
    /// </summary>
    public async Task<IReadOnlyList<PlacementRule>> GetActiveAsync(CancellationToken ct = default) =>
        await context.PlacementRules
            .Where(rule => rule.Status == PlacementRuleStatus.Active)
            .OrderByDescending(rule => rule.Priority)
            .ThenBy(rule => rule.Name.Namespace).ThenBy(rule => rule.Name.Name)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PlacementRule>> GetByStatusAsync(
        PlacementRuleStatus status,
        CancellationToken ct = default) =>
        await context.PlacementRules
            .Where(rule => rule.Status == status)
            .OrderBy(rule => rule.Name.Namespace).ThenBy(rule => rule.Name.Name)
            .ToListAsync(ct);
}
