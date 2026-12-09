using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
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


    /// <summary>The rows <paramref name="filter"/> matches, a keyset page at a time (ADR009).</summary>
    Task<Page<ComponentModel>> ListAsync(
        ListComponentsFilter filter,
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

public sealed record ListComponentsFilter(
    string? Search = null,
    [property: AcceptedValues(typeof(ComponentStatus))] string? Status = null,
    [property: AcceptedValues(typeof(LifecycleStage))] string? Lifecycle = null,
    Guid? SoftwareSystemId = null,
    Guid? BlueprintId = null,
    Guid? ParentComponentId = null,
    IReadOnlyList<Guid>? OwnerIds = null);

/// <summary>The rows of <see cref="ListComponentsFilter"/>, a keyset page at a time.</summary>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record ListComponentsQuery(ListComponentsFilter Filter, PagingArguments Paging)
    : IQuery<ListComponentsQuery, Page<ComponentModel>>;

internal sealed class ListComponentsQueryHandler(IComponentReadStore store)
    : IRequestHandler<ListComponentsQuery, ValueTask<Page<ComponentModel>>>
{
    public async ValueTask<Page<ComponentModel>> Handle(
        ListComponentsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request.Filter, request.Paging, cancellationToken);
}
