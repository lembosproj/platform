using GreenDonut.Data;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Governance;

internal sealed class PolicyReadStore(OrchestratorDbContext context) : IPolicyReadStore
{
    public async Task<PolicyModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(policy => policy.Id == id, ct));

    public async Task<PolicyModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            policy => policy.Name.Namespace == name.Namespace && policy.Name.Name == name.Name, ct));

    public async Task<PagedResult<PolicyModel>> ListAsync(
        ListPoliciesQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var rows = await source.Skip(skip).Take(pageSize).ToListAsync(ct);
        var items = rows.Select(policy => MapIfInPhase(policy, query)).OfType<PolicyModel>().ToList();

        return new PagedResult<PolicyModel>(items, page, pageSize, total);
    }

    public async Task<Page<PolicyModel>> ListPageAsync(
        ListPoliciesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, policy => MapIfInPhase(policy, filter));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Policy> Listed(ListPoliciesQuery query)
    {
        var source = context.Policies.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(policy =>
                policy.Name.Name.Contains(term) ||
                policy.Name.Namespace.Contains(term) ||
                (policy.Description != null && policy.Description.Contains(term)));
        }

        if (Enum.TryParse<PolicyStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(policy => policy.Status == status);
        if (Enum.TryParse<PolicyCategory>(query.Category, ignoreCase: true, out var category))
            source = source.Where(policy => policy.Category == category);

        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(policy => owners.Contains(policy.OwnerId));

        // Versions are included here and nowhere else on this path: the evaluation-phase filter asks which
        // version is effective, and that is the aggregate's decision rather than a column. The read model
        // does not carry them — the schema resolves a policy's versions through the batch below.
        return source
            .Include(policy => policy.Versions)
            .Include(policy => policy.CreatedBy)
            .Include(policy => policy.LastModifiedBy)
            .OrderBy(policy => policy.Name.Namespace).ThenBy(policy => policy.Name.Name).ThenBy(policy => policy.Id);
    }

    /// <summary>The policy's model, or null when its effective version is not in the phase asked for.</summary>
    private static PolicyModel? MapIfInPhase(Policy policy, ListPoliciesQuery query) =>
        !Enum.TryParse<PolicyEvaluationPhase>(query.EvaluationPhase, ignoreCase: true, out var phase)
        || policy.EffectiveVersion?.EvaluationPhase == phase
            ? Map(policy)
            : null;

    public async Task<IReadOnlyDictionary<Guid, PolicyModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var policies = await Detailed().Where(policy => ids.Contains(policy.Id)).ToListAsync(ct);
        return policies.ToDictionary(policy => policy.Id, policy => Map(policy)!);
    }

    public async Task<ILookup<Guid, PolicyVersionDto>> GetVersionsForPoliciesAsync(
        IReadOnlyList<Guid> policyIds,
        CancellationToken ct = default)
    {
        var policies = await context.Policies.AsNoTracking()
            .Include(policy => policy.Versions)
            .Where(policy => policyIds.Contains(policy.Id))
            .ToListAsync(ct);

        return policies
            .SelectMany(policy => policy.Versions
                .OrderBy(version => version.VersionTag, StringComparer.Ordinal)
                .Select(version => (
                policy.Id,
                Version: version,
                // Policy.EffectiveVersion is the aggregate's decision and it depends on the policy's own
                // status — a suspended policy has no effective version even though it has published ones.
                // Nothing outside the aggregate can work that out, so the answer travels with the version.
                IsEffective: version.Id == policy.EffectiveVersion?.Id)))
            .ToLookup(row => row.Id, row => MapVersion(row.Version, row.IsEffective));
    }

    // No Include of Versions: versions are a batched field on the schema's Policy type.
    private IQueryable<Policy> Detailed() =>
        context.Policies.AsNoTracking()
            .Include(policy => policy.CreatedBy)
            .Include(policy => policy.LastModifiedBy);

    private static PolicyModel? Map(Policy? policy) =>
        policy is null ? null : new PolicyModel(
            policy.Id,
            policy.Name.Namespace,
            policy.Name.Name,
            policy.Name.ToString(),
            policy.Category,
            policy.Status,
            policy.OwnerId,
            policy.Description,
            ReadStoreMapping.ToScopeDto(policy.Scope),
            ReadStoreMapping.ToAudit(policy));

    private static PolicyVersionDto MapVersion(PolicyVersion version, bool isEffective = false) => new(
        version.Id,
        version.OwnerEntityId,
        version.VersionTag,
        version.Status,
        version.Enforcement,
        version.EvaluationPhase,
        [.. version.Rules.Select(PolicyRuleMapping.ToModel)],
        version.DescribeRules(),
        version.ExternalEvaluatorRef,
        version.ContentHash,
        version.IsResolvable,
        version.Description,
        isEffective,
        [.. version.Conditions.Select(PolicyRuleMapping.ToModel)],
        version.ApprovalRequirement is { } approval
            ? new PolicyApprovalRequirementDto(approval.Approvers, approval.Scope.ToString())
            : null,
        version.ReleaseQueue);
}
