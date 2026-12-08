using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog.Components;

// ── Read models ──

/// <summary>
/// A component as a caller reads it.
/// </summary>
/// <remarks>
/// <see cref="Dependencies"/> stays a member and is not a batched field. It is a converted JSON column on the
/// component's own row, so it arrives with the entity and costs nothing extra to carry.
/// </remarks>
public sealed record ComponentModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    Guid BlueprintId,
    string Lifecycle,
    ComponentStatus Status,
    Guid OwnerId,
    Guid SoftwareSystemId,
    Guid? ParentComponentId,
    IReadOnlyList<CatalogDependencyDto> Dependencies,
    CatalogMetadataDto Metadata,
    AuditDto Audit);

// ── Read store ──

/// <inheritdoc cref="BusinessDomains.IBusinessDomainReadStore"/>
public interface IComponentReadStore
{
    Task<ComponentModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<ComponentModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);

    Task<PagedResult<ComponentModel>> ListAsync(ListComponentsQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<ComponentModel>> ListPageAsync(
        ListComponentsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field that resolves a component per parent costs one query rather than N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ComponentModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetComponentByIdQuery(Guid Id)
    : IQuery<GetComponentByIdQuery, ComponentModel?>;

internal sealed class GetComponentByIdQueryHandler(IComponentReadStore store)
    : IRequestHandler<GetComponentByIdQuery, ValueTask<ComponentModel?>>
{
    public async ValueTask<ComponentModel?> Handle(
        GetComponentByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetComponentByNameQuery(string Name)
    : IQuery<GetComponentByNameQuery, ComponentModel?>;

internal sealed class GetComponentByNameQueryHandler(IComponentReadStore store)
    : IRequestHandler<GetComponentByNameQuery, ValueTask<ComponentModel?>>
{
    public async ValueTask<ComponentModel?> Handle(
        GetComponentByNameQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record ListComponentsQuery(
    string? Search = null,
    string? Status = null,
    string? Lifecycle = null,
    Guid? SoftwareSystemId = null,
    Guid? BlueprintId = null,
    Guid? ParentComponentId = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListComponentsQuery, PagedResult<ComponentModel>>;

internal sealed class ListComponentsQueryHandler(IComponentReadStore store)
    : IRequestHandler<ListComponentsQuery, ValueTask<PagedResult<ComponentModel>>>
{
    public async ValueTask<PagedResult<ComponentModel>> Handle(
        ListComponentsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListComponentsQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record ListComponentsPageQuery(ListComponentsQuery Filter, PagingArguments Paging)
    : IQuery<ListComponentsPageQuery, Page<ComponentModel>>;

internal sealed class ListComponentsPageQueryHandler(IComponentReadStore store)
    : IRequestHandler<ListComponentsPageQuery, ValueTask<Page<ComponentModel>>>
{
    public async ValueTask<Page<ComponentModel>> Handle(
        ListComponentsPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}
