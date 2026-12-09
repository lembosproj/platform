using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog.BusinessDomains;

// ── Read models ──

/// <summary>A business domain as a caller reads it.</summary>
public sealed record BusinessDomainModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    BusinessDomainType Type,
    BusinessDomainStatus Status,
    Guid OwnerId,
    Guid? ParentBusinessDomainId,
    CatalogMetadataDto Metadata,
    AuditDto Audit);

// ── Read store ──

/// <summary>
/// The read side for business domains.
/// </summary>
/// <remarks>
/// A port, not a repository, and it returns read models, not aggregates. A query never loads an aggregate (ADR003), so
/// nothing on this path can change one by accident or be shaped by invariants that exist for writes. The
/// implementation projects straight to the read model in SQL.
/// </remarks>
public interface IBusinessDomainReadStore
{
    Task<BusinessDomainModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<BusinessDomainModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);


    /// <summary>The rows <paramref name="filter"/> matches, a keyset page at a time (ADR009).</summary>
    Task<Page<BusinessDomainModel>> ListAsync(
        ListBusinessDomainsFilter filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>Batched by-id lookup, so a field resolving a domain per parent costs one query rather than N.</summary>
    Task<IReadOnlyDictionary<Guid, BusinessDomainModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.CatalogDomainsRead)]
public sealed record GetBusinessDomainByIdQuery(Guid Id)
    : IQuery<GetBusinessDomainByIdQuery, BusinessDomainModel?>;

internal sealed class GetBusinessDomainByIdQueryHandler(IBusinessDomainReadStore store)
    : IRequestHandler<GetBusinessDomainByIdQuery, ValueTask<BusinessDomainModel?>>
{
    public async ValueTask<BusinessDomainModel?> Handle(
        GetBusinessDomainByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogDomainsRead)]
public sealed record GetBusinessDomainByNameQuery(string Name)
    : IQuery<GetBusinessDomainByNameQuery, BusinessDomainModel?>;

internal sealed class GetBusinessDomainByNameQueryHandler(IBusinessDomainReadStore store)
    : IRequestHandler<GetBusinessDomainByNameQuery, ValueTask<BusinessDomainModel?>>
{
    public async ValueTask<BusinessDomainModel?> Handle(
        GetBusinessDomainByNameQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

public sealed record ListBusinessDomainsFilter(
    string? Search = null,
    [property: AcceptedValues(typeof(BusinessDomainStatus))] string? Status = null,
    [property: AcceptedValues(typeof(BusinessDomainType))] string? Type = null,
    Guid? ParentBusinessDomainId = null,
    IReadOnlyList<Guid>? OwnerIds = null);

/// <summary>The rows of <see cref="ListBusinessDomainsFilter"/>, a keyset page at a time.</summary>
[RequiresPermission(PermissionNames.CatalogDomainsRead)]
public sealed record ListBusinessDomainsQuery(ListBusinessDomainsFilter Filter, PagingArguments Paging)
    : IQuery<ListBusinessDomainsQuery, Page<BusinessDomainModel>>;

internal sealed class ListBusinessDomainsQueryHandler(IBusinessDomainReadStore store)
    : IRequestHandler<ListBusinessDomainsQuery, ValueTask<Page<BusinessDomainModel>>>
{
    public async ValueTask<Page<BusinessDomainModel>> Handle(
        ListBusinessDomainsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request.Filter, request.Paging, cancellationToken);
}
