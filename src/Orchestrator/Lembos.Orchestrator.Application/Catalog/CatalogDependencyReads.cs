using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog;

/// <summary>
/// One of a subject's dependencies that one of its spec versions in service reads, so it cannot be removed.
/// </summary>
/// <param name="TargetType">The entry's type, as a dependency names it: <c>component</c> or <c>resource</c>.</param>
/// <param name="OutputKeys">Which of the entry's outputs the version reads. Distinct, in name order.</param>
public sealed record DependencyReadDto(
    Guid TargetId,
    string TargetType,
    string VersionTag,
    IReadOnlyList<string> OutputKeys);

/// <summary>
/// For each component, the dependencies its spec versions in service read. Batched, so a field per component costs one
/// query.
/// </summary>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record ListComponentDependencyReadsQuery(IReadOnlyList<Guid> ComponentIds)
    : IQuery<ListComponentDependencyReadsQuery, IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>>;

internal sealed class ListComponentDependencyReadsQueryHandler(IInstanceSpecReader specs)
    : IRequestHandler<ListComponentDependencyReadsQuery, ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>>>
{
    public async ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>> Handle(
        ListComponentDependencyReadsQuery request,
        CancellationToken cancellationToken) =>
        await DependencyReads.ForAsync(specs, CatalogEntityTypes.Component, request.ComponentIds, cancellationToken);
}

/// <summary>For each resource, the dependencies its spec versions in service read.</summary>
[RequiresPermission(PermissionNames.CatalogResourcesRead)]
public sealed record ListResourceDependencyReadsQuery(IReadOnlyList<Guid> ResourceIds)
    : IQuery<ListResourceDependencyReadsQuery, IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>>;

internal sealed class ListResourceDependencyReadsQueryHandler(IInstanceSpecReader specs)
    : IRequestHandler<ListResourceDependencyReadsQuery, ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>>>
{
    public async ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>> Handle(
        ListResourceDependencyReadsQuery request,
        CancellationToken cancellationToken) =>
        await DependencyReads.ForAsync(specs, CatalogEntityTypes.Resource, request.ResourceIds, cancellationToken);
}

internal static class DependencyReads
{
    /// <returns>Only the subjects whose versions read something. A subject with no key reads nothing.</returns>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>> ForAsync(
        IInstanceSpecReader specs,
        string subjectType,
        IReadOnlyList<Guid> subjectIds,
        CancellationToken cancellationToken)
    {
        var reads = await specs.ListInServiceDependencyReadsAsync(
            [.. subjectIds.Select(id => EntityRef.To(subjectType, id))], cancellationToken);

        return reads
            .GroupBy(read => read.Subject.Id)
            .ToDictionary(
                group => group.Key,
                IReadOnlyList<DependencyReadDto> (group) =>
                [
                    .. group.Select(read => new DependencyReadDto(
                        read.Target.Id, read.Target.Type, read.VersionTag, read.OutputKeys))
                ]);
    }
}
