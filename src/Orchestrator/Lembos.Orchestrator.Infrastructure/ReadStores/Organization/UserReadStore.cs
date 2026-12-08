using GreenDonut.Data;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Organization;

internal sealed class UserReadStore(OrchestratorDbContext context) : IUserReadStore
{
    public async Task<UserModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(user => user.Id == id, ct));

    public async Task<IReadOnlyDictionary<Guid, UserModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var users = await Detailed().Where(user => ids.Contains(user.Id)).ToListAsync(ct);
        return users.ToDictionary(user => user.Id, user => Map(user)!);
    }

    public async Task<ILookup<Guid, UserRoleDto>> GetRolesForUsersAsync(
        IReadOnlyList<Guid> userIds,
        CancellationToken ct = default)
    {
        var users = await context.Users.AsNoTracking()
            .Include(user => user.Roles)
            .Where(user => userIds.Contains(user.Id))
            .ToListAsync(ct);

        return users
            .SelectMany(user => user.Roles
                .OrderBy(role => role.Name, StringComparer.Ordinal)
                .Select(role => (user.Id, Role: role)))
            .ToLookup(row => row.Id, row => new UserRoleDto(row.Role.Id, row.Role.Name, row.Role.IsBuiltIn));
    }

    public async Task<ILookup<Guid, UserGroupDto>> GetGroupsForUsersAsync(
        IReadOnlyList<Guid> userIds,
        CancellationToken ct = default)
    {
        var users = await context.Users.AsNoTracking()
            .Include(user => user.Groups)
            .Where(user => userIds.Contains(user.Id))
            .ToListAsync(ct);

        return users
            .SelectMany(user => user.Groups
                .OrderBy(group => group.Name, StringComparer.Ordinal)
                .Select(group => (user.Id, Group: group)))
            .ToLookup(row => row.Id, row => new UserGroupDto(row.Group.Id, row.Group.Name));
    }

    public async Task<PagedResult<UserModel>> ListAsync(
        ListUsersQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<UserModel>([.. items.Select(user => Map(user)!)], page, pageSize, total);
    }

    public async Task<Page<UserModel>> ListPageAsync(
        ListUsersQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, user => Map(user));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<User> Listed(ListUsersQuery query)
    {
        var source = context.Users.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(user => user.Name.Contains(term) || user.Email.Contains(term));
        }

        if (Enum.TryParse<PrincipalStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(user => user.Status == status);
        if (query.GroupId is { } groupId)
            source = source.Where(user => user.Groups.Any(group => group.Id == groupId));
        if (query.RoleId is { } roleId)
            source = source.Where(user => user.Roles.Any(role => role.Id == roleId));

        return source
            .Include(user => user.CreatedBy)
            .Include(user => user.LastModifiedBy)
            .OrderBy(user => user.Name)
            .ThenBy(user => user.Id);
    }

    /// <summary>See <c>Principal.EffectivePermissions</c>, which owns the rule.</summary>
    public async Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        var user = await context.Users.AsNoTracking()
            .Include(candidate => candidate.Roles)
            .FirstOrDefaultAsync(candidate => candidate.Id == userId, ct);

        return user?.EffectivePermissions ?? [];
    }

    public async Task<IReadOnlyList<Guid>> GetGroupIdsAsync(Guid userId, CancellationToken ct = default) =>
        await context.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .SelectMany(user => user.Groups.Select(group => group.Id))
            .ToListAsync(ct);

    // No Include of Roles or Groups: both are batched fields on the schema's User type.
    private IQueryable<User> Detailed() =>
        context.Users.AsNoTracking()
            .Include(user => user.CreatedBy)
            .Include(user => user.LastModifiedBy);

    private static UserModel? Map(User? user) =>
        user is null ? null : new UserModel(
            user.Id,
            user.Name,
            user.Email,
            user.Description,
            user.Status,
            [.. user.Tags],
            ReadStoreMapping.ToLinks(user.Links),
            user.AwaitsIdentitySync,
            ReadStoreMapping.ToAudit(user));
}
