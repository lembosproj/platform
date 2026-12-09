using GreenDonut.Data;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

internal sealed class ApiReadStore(OrchestratorDbContext context) : IApiReadStore
{
    public async Task<ApiModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(api => api.Id == id, ct));

    public async Task<ApiModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            api => api.Name.Namespace == name.Namespace && api.Name.Name == name.Name, ct));

    public async Task<IReadOnlyDictionary<Guid, ApiModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var apis = await Detailed().Where(api => ids.Contains(api.Id)).ToListAsync(ct);
        return apis.ToDictionary(api => api.Id, api => Map(api)!);
    }

    public async Task<ILookup<Guid, ApiSpecVersionDto>> GetSpecVersionsForApisAsync(
        IReadOnlyList<Guid> apiIds,
        CancellationToken ct = default)
    {
        // Included rather than projected with SelectMany: the projection needs SQL APPLY, which Postgres
        // has and SQLite does not, and the repository tests run on SQLite. An Include is one round trip
        // either way, which is the property this method exists to provide.
        var apis = await context.Apis.AsNoTracking()
            .Include(api => api.Versions)
            .Where(api => apiIds.Contains(api.Id))
            .ToListAsync(ct);

        return apis
            .SelectMany(api =>
            {
                var latest = api.LatestPublished?.Id;
                return api.Versions.Select(version => (api.Id, Revision: version, IsLatest: version.Id == latest));
            })
            .OrderBy(row => row.Revision.VersionTag, StringComparer.Ordinal)
            .ToLookup(row => row.Id, row => ToSpecVersion(row.Revision, row.IsLatest));
    }

    public async Task<Page<ApiModel>> ListAsync(
        ListApisFilter filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, api => Map(api));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Api> Listed(ListApisFilter query)
    {
        var source = context.Apis.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(api =>
                api.Name.Name.Contains(term) ||
                api.Name.Namespace.Contains(term) ||
                (api.Metadata.Description != null && api.Metadata.Description.Contains(term)));
        }

        if (RequestMapping.ToFilter<ApiStatus>(query.Status, "status") is { } status)
            source = source.Where(api => api.Status == status);
        if (RequestMapping.ToFilter<ApiType>(query.Type, "type") is { } type)
            source = source.Where(api => api.Type == type);
        if (RequestMapping.ToLifecycleFilter(query.Lifecycle) is { } lifecycle)
            source = source.Where(api => api.Lifecycle == lifecycle);
        if (query.SoftwareSystemId is { } systemId)
            source = source.Where(api => api.SoftwareSystemId == systemId);

        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(api => owners.Contains(api.OwnerId));

        // No Include of Versions here, and none in Detailed() either: the schema resolves an Api's spec
        // versions through GetSpecVersionsForApisAsync, batched across the whole page. Including them would
        // make a list of 25 APIs a list of all their history — the very thing the old summary type existed
        // to avoid, now avoided without a second type.
        return source
            .Include(api => api.CreatedBy)
            .Include(api => api.LastModifiedBy)
            .OrderBy(api => api.Name.Namespace).ThenBy(api => api.Name.Name).ThenBy(api => api.Id);
    }

    private IQueryable<Api> Detailed() =>
        context.Apis.AsNoTracking()
            .Include(api => api.CreatedBy)
            .Include(api => api.LastModifiedBy);

    private static ApiSpecVersionDto ToSpecVersion(ApiSpecVersion version, bool isLatestPublished) =>
        new(version.Id,
            version.VersionTag,
            version.Status,
            version.Content,
            version.ContentType,
            version.Url,
            version.Description,
            version.ContentHash,
            version.IsResolvable,
            version.IsPreferred,
            isLatestPublished);

    private static ApiModel? Map(Api? api) =>
        api is null ? null : new ApiModel(
            api.Id,
            api.Name.Namespace,
            api.Name.Name,
            api.Name.ToString(),
            api.Type,
            api.Lifecycle.Value,
            api.Status,
            api.OwnerId,
            api.SoftwareSystemId,
            ReadStoreMapping.ToMetadata(api.Metadata),
            ReadStoreMapping.ToAudit(api));
}
