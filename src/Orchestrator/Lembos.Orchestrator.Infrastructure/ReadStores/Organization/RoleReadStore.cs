using GreenDonut.Data;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Organization;

internal sealed class RoleReadStore(OrchestratorDbContext context) : IRoleReadStore
{
    public async Task<RoleModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(role => role.Id == id, ct));

    public async Task<IReadOnlyDictionary<Guid, RoleModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var roles = await Detailed().Where(role => ids.Contains(role.Id)).ToListAsync(ct);
        return roles.ToDictionary(role => role.Id, role => Map(role)!);
    }

    public async Task<Page<RoleModel>> ListAsync(
        ListRolesFilter filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, role => Map(role));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Role> Listed(ListRolesFilter query)
    {
        var source = context.Roles.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(role =>
                role.Name.Contains(term) || (role.Description != null && role.Description.Contains(term)));
        }

        if (RequestMapping.ToFilter<RoleStatus>(query.Status, "status") is { } status)
            source = source.Where(role => role.Status == status);
        if (query.IsBuiltIn is { } isBuiltIn)
            source = source.Where(role => role.IsBuiltIn == isBuiltIn);

        // Permissions are a converted column, so they arrive with the row rather than needing a join —
        // which is why the read model carries them and a count is a resolver over them.
        return source
            .Include(role => role.CreatedBy)
            .Include(role => role.LastModifiedBy)
            .OrderBy(role => role.Name).ThenBy(role => role.Id);
    }

    private IQueryable<Role> Detailed() =>
        context.Roles.AsNoTracking()
            .Include(role => role.CreatedBy)
            .Include(role => role.LastModifiedBy);

    private static RoleModel? Map(Role? role) =>
        role is null ? null : new RoleModel(
            role.Id,
            role.Name,
            role.Description,
            role.IsBuiltIn,
            role.Status,
            [.. role.Permissions.Select(permission => permission.ToString()).Order(StringComparer.Ordinal)],
            role.AwaitsIdentitySync,
            ReadStoreMapping.ToAudit(role));
}
