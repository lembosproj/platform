using DispatchR.Abstractions.Send;
using GreenDonut.Data;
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


    /// <summary>The rows <paramref name="filter"/> matches, a keyset page at a time (ADR009).</summary>
    Task<Page<SoftwareSystemModel>> ListAsync(
        ListSoftwareSystemsFilter filter,
        PagingArguments paging,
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

public sealed record ListSoftwareSystemsFilter(
    string? Search = null,
    [property: AcceptedValues(typeof(SoftwareSystemStatus))] string? Status = null,
    Guid? BusinessDomainId = null,
    IReadOnlyList<Guid>? OwnerIds = null);

/// <summary>The rows of <see cref="ListSoftwareSystemsFilter"/>, a keyset page at a time.</summary>
[RequiresPermission(PermissionNames.CatalogSystemsRead)]
public sealed record ListSoftwareSystemsQuery(ListSoftwareSystemsFilter Filter, PagingArguments Paging)
    : IQuery<ListSoftwareSystemsQuery, Page<SoftwareSystemModel>>;

internal sealed class ListSoftwareSystemsQueryHandler(ISoftwareSystemReadStore store)
    : IRequestHandler<ListSoftwareSystemsQuery, ValueTask<Page<SoftwareSystemModel>>>
{
    public async ValueTask<Page<SoftwareSystemModel>> Handle(
        ListSoftwareSystemsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request.Filter, request.Paging, cancellationToken);
}
