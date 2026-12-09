using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog.Apis;

// ── Read models ──

/// <summary>One published or drafted version of an Api's specification.</summary>
/// <param name="Content">
/// The specification body, when the version carries one inline and does not point at a URL. It is on the read model
/// because a draft must be editable. A form that could not show what the draft says now would ask the reader to retype
/// a whole contract to change one line of it. No caller has to select it, so a list of versions does not become a list
/// of documents.
/// </param>
/// <param name="IsLatestPublished">
/// Whether it is the Api's latest published version, by the platform's own rule (the most recently published one
/// still preferred), so no client needs to rank versions itself.
/// </param>
public sealed record ApiSpecVersionDto(
    Guid Id,
    string VersionTag,
    VersionStatus Status,
    string? Content,
    string? ContentType,
    string? Url,
    string? Description,
    string? ContentHash,
    bool IsResolvable,
    bool IsPreferred,
    bool IsLatestPublished);

/// <summary>
/// An Api as a caller reads it.
/// </summary>
/// <remarks>
/// The spec versions are <em>not</em> a member here, on purpose. They are a collection of unbounded size, and their
/// cost is worth paying only when a caller asks for them. So they are a batched field on the schema's <c>Api</c> type,
/// over <see cref="IApiReadStore.GetSpecVersionsForApisAsync"/>. This lets one read model serve both <c>api(id:)</c>
/// and <c>apis</c>, and a list query does not load every version of every Api on the page.
/// </remarks>
public sealed record ApiModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    ApiType Type,
    string Lifecycle,
    ApiStatus Status,
    Guid OwnerId,
    Guid? SoftwareSystemId,
    CatalogMetadataDto Metadata,
    AuditDto Audit);

// ── Read store ──

/// <inheritdoc cref="BusinessDomains.IBusinessDomainReadStore"/>
public interface IApiReadStore
{
    Task<ApiModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<ApiModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);


    /// <summary>The rows <paramref name="filter"/> matches, a keyset page at a time (ADR009).</summary>
    Task<Page<ApiModel>> ListAsync(ListApisFilter filter, PagingArguments paging, CancellationToken ct = default);

    /// <summary>Batched by-id lookup, so a field resolving an Api per parent costs one query rather than N.</summary>
    Task<IReadOnlyDictionary<Guid, ApiModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>
    /// The spec versions of several Apis at once, keyed by Api id. Empty for an Api that has none, so a
    /// caller distinguishes "no versions" from "not loaded" without a second round trip.
    /// </summary>
    Task<ILookup<Guid, ApiSpecVersionDto>> GetSpecVersionsForApisAsync(
        IReadOnlyList<Guid> apiIds,
        CancellationToken ct = default);
}

// ── Queries ──

[RequiresPermission(PermissionNames.CatalogApisRead)]
public sealed record GetApiByIdQuery(Guid Id) : IQuery<GetApiByIdQuery, ApiModel?>;

internal sealed class GetApiByIdQueryHandler(IApiReadStore store)
    : IRequestHandler<GetApiByIdQuery, ValueTask<ApiModel?>>
{
    public async ValueTask<ApiModel?> Handle(GetApiByIdQuery request, CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogApisRead)]
public sealed record GetApiByNameQuery(string Name) : IQuery<GetApiByNameQuery, ApiModel?>;

internal sealed class GetApiByNameQueryHandler(IApiReadStore store)
    : IRequestHandler<GetApiByNameQuery, ValueTask<ApiModel?>>
{
    public async ValueTask<ApiModel?> Handle(GetApiByNameQuery request, CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

public sealed record ListApisFilter(
    string? Search = null,
    [property: AcceptedValues(typeof(ApiStatus))] string? Status = null,
    [property: AcceptedValues(typeof(ApiType))] string? Type = null,
    [property: AcceptedValues(typeof(LifecycleStage))] string? Lifecycle = null,
    Guid? SoftwareSystemId = null,
    IReadOnlyList<Guid>? OwnerIds = null);

/// <summary>The rows of <see cref="ListApisFilter"/>, a keyset page at a time.</summary>
[RequiresPermission(PermissionNames.CatalogApisRead)]
public sealed record ListApisQuery(ListApisFilter Filter, PagingArguments Paging)
    : IQuery<ListApisQuery, Page<ApiModel>>;

internal sealed class ListApisQueryHandler(IApiReadStore store)
    : IRequestHandler<ListApisQuery, ValueTask<Page<ApiModel>>>
{
    public async ValueTask<Page<ApiModel>> Handle(
        ListApisQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request.Filter, request.Paging, cancellationToken);
}
