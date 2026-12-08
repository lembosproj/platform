using GreenDonut.Data;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

internal sealed class PlacementRuleReadStore(OrchestratorDbContext context) : IPlacementRuleReadStore
{
    public async Task<PlacementRuleDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(rule => rule.Id == id, ct));

    public async Task<PagedResult<PlacementRuleDto>> ListAsync(
        ListPlacementRulesQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<PlacementRuleDto>([.. items.Select(item => Map(item)!)], page, pageSize, total);
    }

    public async Task<Page<PlacementRuleDto>> ListPageAsync(
        ListPlacementRulesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, item => Map(item));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<PlacementRule> Listed(ListPlacementRulesQuery query)
    {
        var source = Detailed();

        if (Enum.TryParse<PlacementRuleStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(rule => rule.Status == status);

        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(rule => owners.Contains(rule.OwnerId));

        // Ordered by priority and name so the page is stable. Final precedence is the resolver's,
        // which compares specificity first — a derived value, so not something to order by in SQL.
        return source
            .OrderByDescending(rule => rule.Priority)
            .ThenBy(rule => rule.Name.Namespace).ThenBy(rule => rule.Name.Name)
            .ThenBy(rule => rule.Id);
    }

    private IQueryable<PlacementRule> Detailed() =>
        context.PlacementRules.AsNoTracking()
            .Include(rule => rule.CreatedBy)
            .Include(rule => rule.LastModifiedBy);

    private static PlacementRuleDto? Map(PlacementRule? rule) =>
        rule is null ? null : new PlacementRuleDto(
            rule.Id,
            rule.Name.ToString(),
            rule.Description,
            rule.Status,
            rule.Mode,
            new WorkloadSelectorDto(
                rule.WorkloadSelector.BusinessDomainRef?.Id,
                rule.WorkloadSelector.SystemRef?.Id,
                rule.WorkloadSelector.SubjectRef?.Type,
                rule.WorkloadSelector.SubjectRef?.Id,
                rule.WorkloadSelector.OwnerRef?.Id,
                rule.WorkloadSelector.BlueprintType?.ToString()),
            new EnvironmentSelectorDto(
                rule.EnvironmentSelector.EnvironmentRef?.Id,
                rule.EnvironmentSelector.EnvironmentType?.ToString(),
                rule.EnvironmentSelector.Stage?.Value),
            AllowedSlots: [.. rule.AllowedSlots.Select(slot => new SlotRefDto(slot.EnvironmentRef.Id, slot.SlotName))],
            rule.Priority,
            rule.Specificity,
            rule.OwnerId,
            ReadStoreMapping.ToAudit(rule));
}
