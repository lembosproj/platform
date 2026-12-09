using DispatchR.Abstractions.Send;
using GreenDonut.Data;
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


    /// <summary>The rows <paramref name="filter"/> matches, a keyset page at a time (ADR009).</summary>
    Task<Page<ResourceModel>> ListAsync(
        ListResourcesFilter filter,
        PagingArguments paging,
        CancellationToken ct = default);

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

public sealed record ListResourcesFilter(
    string? Search = null,
    [property: AcceptedValues(typeof(ResourceStatus))] string? Status = null,
    Guid? SoftwareSystemId = null,
    Guid? BlueprintId = null,
    IReadOnlyList<Guid>? OwnerIds = null);

/// <summary>The rows of <see cref="ListResourcesFilter"/>, a keyset page at a time.</summary>
[RequiresPermission(PermissionNames.CatalogResourcesRead)]
public sealed record ListResourcesQuery(ListResourcesFilter Filter, PagingArguments Paging)
    : IQuery<ListResourcesQuery, Page<ResourceModel>>;

internal sealed class ListResourcesQueryHandler(IResourceReadStore store)
    : IRequestHandler<ListResourcesQuery, ValueTask<Page<ResourceModel>>>
{
    public async ValueTask<Page<ResourceModel>> Handle(
        ListResourcesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request.Filter, request.Paging, cancellationToken);
}
