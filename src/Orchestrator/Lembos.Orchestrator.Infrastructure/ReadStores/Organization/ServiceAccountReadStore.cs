using GreenDonut.Data;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Organization;

internal sealed class ServiceAccountReadStore(OrchestratorDbContext context) : IServiceAccountReadStore
{
    public async Task<ServiceAccountModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(candidate => candidate.Id == id, ct));

    public async Task<IReadOnlyDictionary<Guid, ServiceAccountModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var accounts = await Detailed().Where(account => ids.Contains(account.Id)).ToListAsync(ct);
        return accounts.ToDictionary(account => account.Id, account => Map(account)!);
    }

    /// <summary>See <c>Principal.EffectivePermissions</c>, which owns the rule.</summary>
    public async Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(
        Guid accountId,
        CancellationToken ct = default)
    {
        var account = await context.Principals.AsNoTracking()
            .OfType<ServiceAccount>()
            .Include(candidate => candidate.Roles)
            .FirstOrDefaultAsync(candidate => candidate.Id == accountId, ct);

        return account?.EffectivePermissions ?? [];
    }

    public async Task<ILookup<Guid, ServiceAccountRoleDto>> GetRolesForAccountsAsync(
        IReadOnlyList<Guid> accountIds,
        CancellationToken ct = default)
    {
        var accounts = await context.Principals.AsNoTracking()
            .OfType<ServiceAccount>()
            .Include(account => account.Roles)
            .Where(account => accountIds.Contains(account.Id))
            .ToListAsync(ct);

        return accounts
            .SelectMany(account => account.Roles
                .OrderBy(role => role.Name, StringComparer.Ordinal)
                .Select(role => (account.Id, Role: role)))
            .ToLookup(row => row.Id, row => new ServiceAccountRoleDto(row.Role.Id, row.Role.Name, row.Role.IsBuiltIn));
    }

    /// <remarks>
    /// A scope grant stores ids, not a relationship that changes when a group is deleted, so names come from a second
    /// query. A grant whose group is gone still reads back, with a null name, so it can be seen and revoked.
    /// </remarks>
    public async Task<ILookup<Guid, ServiceAccountScopeDto>> GetScopesForAccountsAsync(
        IReadOnlyList<Guid> accountIds,
        CancellationToken ct = default)
    {
        var accounts = await context.Principals.AsNoTracking()
            .OfType<ServiceAccount>()
            .Where(account => accountIds.Contains(account.Id))
            .ToListAsync(ct);

        var scopeIds = accounts.SelectMany(account => account.ScopeGroupIds).Distinct().ToList();
        var names = await context.Groups.AsNoTracking()
            .Where(group => scopeIds.Contains(group.Id))
            .ToDictionaryAsync(group => group.Id, group => group.Name, ct);

        return accounts
            .SelectMany(account => account.ScopeGroupIds.Select(scopeId => (account.Id, ScopeId: scopeId)))
            .ToLookup(
                row => row.Id,
                row => new ServiceAccountScopeDto(row.ScopeId, names.GetValueOrDefault(row.ScopeId)));
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetScopeCountsForAccountsAsync(
        IReadOnlyList<Guid> accountIds,
        CancellationToken ct = default)
    {
        // ScopeGroupIds is a converted column, so it arrives with the row and the count is taken in
        // memory — but only over the accounts asked for, and without touching the Groups table at all.
        var accounts = await context.Principals.AsNoTracking()
            .OfType<ServiceAccount>()
            .Where(account => accountIds.Contains(account.Id))
            .ToListAsync(ct);

        return accounts.ToDictionary(account => account.Id, account => account.ScopeGroupIds.Count);
    }

    public async Task<PagedResult<ServiceAccountModel>> ListAsync(
        ListServiceAccountsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<ServiceAccountModel>([.. items.Select(account => Map(account)!)], page, pageSize, total);
    }

    public async Task<Page<ServiceAccountModel>> ListPageAsync(
        ListServiceAccountsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, account => Map(account));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<ServiceAccount> Listed(ListServiceAccountsQuery query)
    {
        var source = context.Principals.AsNoTracking().OfType<ServiceAccount>();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(account => account.Name.Contains(term));
        }

        if (Enum.TryParse<PrincipalStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(account => account.Status == status);

        if (query.RequiresDelegation is { } requiresDelegation)
            source = source.Where(account => account.RequiresDelegation == requiresDelegation);

        // The audit actor is included rather than projected away: "who created this integration" is the
        // question a list of machine principals is usually being read to answer.
        return source
            .Include(account => account.CreatedBy)
            .Include(account => account.LastModifiedBy)
            .OrderBy(account => account.Name)
            .ThenBy(account => account.Id);
    }

    // No Include of Roles: it is a batched field on the schema's ServiceAccount type.
    private IQueryable<ServiceAccount> Detailed() =>
        context.Principals.AsNoTracking()
            .OfType<ServiceAccount>()
            .Include(account => account.CreatedBy)
            .Include(account => account.LastModifiedBy);

    public async Task<ServiceAccountSyncModel?> GetForSyncAsync(Guid id, CancellationToken ct = default)
    {
        var account = await context.Principals.AsNoTracking()
            .OfType<ServiceAccount>()
            .Include(candidate => candidate.Roles)
            .FirstOrDefaultAsync(candidate => candidate.Id == id, ct);

        return account?.ClientId is null ? null : new ServiceAccountSyncModel(
            account.Id,
            account.Name,
            account.ClientId,
            account.Status,
            account.RequiresDelegation,
            account.IsDeclared,
            [.. account.Roles
                .OrderBy(role => role.Name, StringComparer.Ordinal)
                .Select(role => new ServiceAccountSyncRoleDto(
                    role.Id, role.Name, role.Status, [.. role.Permissions.Select(permission => permission.ToString())]))],
            [.. account.Keys.Select(key => new ServiceAccountSyncKeyDto(key.KeyId, key.PublicKeyPem))],
            account.AwaitsProvisioning,
            account.AwaitsProvisioning ? account.CredentialIssuedAt : null);
    }

    private static ServiceAccountModel? Map(ServiceAccount? account) =>
        account is null ? null : new ServiceAccountModel(
            account.Id,
            account.Name,
            account.Description,
            account.Status,
            account.HasUnboundedReach,
            account.ReachesWholeOrganization,
            account.RequiresDelegation,
            account.ClientId,
            account.OwnerGroupId,
            account.IsDeclared,
            [.. account.Keys.OrderBy(key => key.AddedAt).Select(key => new ServiceAccountKeyDto(key.KeyId, key.Algorithm, key.AddedAt))],
            account.AwaitsProvisioning,
            account.CredentialIssuedAt,
            account.ProvisionedAt,
            ReadStoreMapping.ToAudit(account));
}
