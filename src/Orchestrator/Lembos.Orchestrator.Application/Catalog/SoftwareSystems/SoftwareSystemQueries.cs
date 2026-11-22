using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog.SoftwareSystems;

// ── Read models ──

/// <summary>A software system as a caller reads it.</summary>
public sealed record SoftwareSystemModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    SoftwareSystemStatus Status,
    Guid OwnerId,
    Guid? BusinessDomainId,
    CatalogMetadataDto Metadata,
    AuditDto Audit);

// ── Read store ──

/// <inheritdoc cref="BusinessDomains.IBusinessDomainReadStore"/>
public interface ISoftwareSystemReadStore
{
    Task<SoftwareSystemModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<SoftwareSystemModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);

    Task<PagedResult<SoftwareSystemModel>> ListAsync(
        ListSoftwareSystemsQuery query,
        CancellationToken ct = default);

    /// <summary>Batched by-id lookup, so a field resolving a system per parent costs one query rather than N.</summary>
    Task<IReadOnlyDictionary<Guid, SoftwareSystemModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.CatalogSystemsRead)]
public sealed record GetSoftwareSystemByIdQuery(Guid Id)
    : IQuery<GetSoftwareSystemByIdQuery, SoftwareSystemModel?>;

internal sealed class GetSoftwareSystemByIdQueryHandler(ISoftwareSystemReadStore store)
    : IRequestHandler<GetSoftwareSystemByIdQuery, ValueTask<SoftwareSystemModel?>>
{
    public async ValueTask<SoftwareSystemModel?> Handle(
        GetSoftwareSystemByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogSystemsRead)]
public sealed record GetSoftwareSystemByNameQuery(string Name)
    : IQuery<GetSoftwareSystemByNameQuery, SoftwareSystemModel?>;

internal sealed class GetSoftwareSystemByNameQueryHandler(ISoftwareSystemReadStore store)
    : IRequestHandler<GetSoftwareSystemByNameQuery, ValueTask<SoftwareSystemModel?>>
{
    public async ValueTask<SoftwareSystemModel?> Handle(
        GetSoftwareSystemByNameQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogSystemsRead)]
public sealed record ListSoftwareSystemsQuery(
    string? Search = null,
    string? Status = null,
    Guid? BusinessDomainId = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListSoftwareSystemsQuery, PagedResult<SoftwareSystemModel>>;

internal sealed class ListSoftwareSystemsQueryHandler(ISoftwareSystemReadStore store)
    : IRequestHandler<ListSoftwareSystemsQuery, ValueTask<PagedResult<SoftwareSystemModel>>>
{
    public async ValueTask<PagedResult<SoftwareSystemModel>> Handle(
        ListSoftwareSystemsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}
