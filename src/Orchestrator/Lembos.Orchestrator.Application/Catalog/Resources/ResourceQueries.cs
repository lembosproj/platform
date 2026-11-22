using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog.Resources;

// ── Read models ──

/// <inheritdoc cref="Components.ComponentModel"/>
public sealed record ResourceModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    Guid BlueprintId,
    ResourceStatus Status,
    Guid OwnerId,
    Guid SoftwareSystemId,
    IReadOnlyList<CatalogDependencyDto> Dependencies,
    CatalogMetadataDto Metadata,
    AuditDto Audit);

// ── Read store ──

/// <inheritdoc cref="BusinessDomains.IBusinessDomainReadStore"/>
public interface IResourceReadStore
{
    Task<ResourceModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<ResourceModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);

    Task<PagedResult<ResourceModel>> ListAsync(ListResourcesQuery query, CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field that resolves a resource per parent costs one query rather than N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ResourceModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.CatalogResourcesRead)]
public sealed record GetResourceByIdQuery(Guid Id) : IQuery<GetResourceByIdQuery, ResourceModel?>;

internal sealed class GetResourceByIdQueryHandler(IResourceReadStore store)
    : IRequestHandler<GetResourceByIdQuery, ValueTask<ResourceModel?>>
{
    public async ValueTask<ResourceModel?> Handle(
        GetResourceByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogResourcesRead)]
public sealed record GetResourceByNameQuery(string Name)
    : IQuery<GetResourceByNameQuery, ResourceModel?>;

internal sealed class GetResourceByNameQueryHandler(IResourceReadStore store)
    : IRequestHandler<GetResourceByNameQuery, ValueTask<ResourceModel?>>
{
    public async ValueTask<ResourceModel?> Handle(
        GetResourceByNameQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogResourcesRead)]
public sealed record ListResourcesQuery(
    string? Search = null,
    string? Status = null,
    Guid? SoftwareSystemId = null,
    Guid? BlueprintId = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListResourcesQuery, PagedResult<ResourceModel>>;

internal sealed class ListResourcesQueryHandler(IResourceReadStore store)
    : IRequestHandler<ListResourcesQuery, ValueTask<PagedResult<ResourceModel>>>
{
    public async ValueTask<PagedResult<ResourceModel>> Handle(
        ListResourcesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}
