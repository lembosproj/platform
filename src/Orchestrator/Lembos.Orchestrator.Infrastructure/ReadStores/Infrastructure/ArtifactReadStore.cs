using GreenDonut.Data;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;

internal sealed class ArtifactReadStore(OrchestratorDbContext context) : IArtifactReadStore
{
    public async Task<ArtifactModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(artifact => artifact.Id == id, ct));

    public async Task<IReadOnlyDictionary<Guid, ArtifactModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var artifacts = await Detailed().Where(artifact => ids.Contains(artifact.Id)).ToListAsync(ct);
        return artifacts.ToDictionary(artifact => artifact.Id, artifact => Map(artifact)!);
    }

    public async Task<PagedResult<ArtifactModel>> ListAsync(
        ListArtifactsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var rows = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<ArtifactModel>([.. rows.Select(artifact => Map(artifact)!)], page, pageSize, total);
    }

    public async Task<Page<ArtifactModel>> ListPageAsync(
        ListArtifactsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, artifact => Map(artifact));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Artifact> Listed(ListArtifactsQuery query)
    {
        var source = context.Artifacts.AsNoTracking();

        if (query.ComponentId is { } componentId)
        {
            var componentRef = EntityRef.To(CatalogEntityTypes.Component, componentId);
            source = source.Where(artifact => artifact.ComponentRef == componentRef);
        }

        if (Enum.TryParse<ArtifactStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(artifact => artifact.Status == status);
        if (!string.IsNullOrWhiteSpace(query.Repository))
            source = source.Where(artifact => artifact.Repository == query.Repository);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(artifact =>
                (artifact.Tag != null && artifact.Tag.Contains(term))
                || artifact.Digest.Contains(term)
                || artifact.Repository.Contains(term));
        }

        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(artifact => owners.Contains(artifact.OwnerId));

        return source
            .Include(artifact => artifact.CreatedBy)
            .Include(artifact => artifact.LastModifiedBy)
            .OrderByDescending(artifact => artifact.PublishedAt)
            .ThenByDescending(artifact => artifact.Id);
    }

    public async Task<IReadOnlyList<ArtifactModel>> ListDeployableAsync(
        Guid componentId,
        int limit,
        CancellationToken ct = default)
    {
        var componentRef = EntityRef.To(CatalogEntityTypes.Component, componentId);
        var safeLimit = limit is < 1 or > Paging.MaxPageSize ? Paging.DefaultPageSize : limit;

        var rows = await Detailed()
            .Where(artifact => artifact.ComponentRef == componentRef
                && artifact.Status == ArtifactStatus.Available)
            .OrderByDescending(artifact => artifact.PublishedAt)
            .Take(safeLimit)
            .ToListAsync(ct);

        return [.. rows.Select(artifact => Map(artifact)!)];
    }

    private IQueryable<Artifact> Detailed() =>
        context.Artifacts.AsNoTracking()
            .Include(artifact => artifact.CreatedBy)
            .Include(artifact => artifact.LastModifiedBy);

    private static ArtifactModel? Map(Artifact? artifact) =>
        artifact is null ? null : new ArtifactModel(
            artifact.Id,
            artifact.ComponentRef.Id,
            artifact.Repository,
            artifact.Digest,
            artifact.Coordinate,
            artifact.Tag,
            artifact.Status,
            artifact.QuarantineReason,
            artifact.IsDeployable,
            new ArtifactProvenanceDto(
                artifact.Provenance.SourceRepository,
                artifact.Provenance.SourceCommit,
                artifact.Provenance.SourceRef,
                artifact.Provenance.BuildRef,
                artifact.Provenance.SignatureRef,
                artifact.Provenance.SbomRef),
            artifact.Provenance.IsSigned,
            artifact.Provenance.HasSbom,
            artifact.OwnerId,
            artifact.PublishedAt,
            ReadStoreMapping.ToAudit(artifact));
}
