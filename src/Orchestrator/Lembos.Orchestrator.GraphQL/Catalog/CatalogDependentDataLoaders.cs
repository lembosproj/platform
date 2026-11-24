using DispatchR;
using Lembos.Orchestrator.Application.Catalog;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog;

/// <summary>Batched lookups along dependency edges: who depends on each target, and what each subject's specs read.</summary>
internal static class CatalogDependentDataLoaders
{
    [DataLoader]
    internal static async Task<ILookup<Guid, CatalogDependentDto>> GetDependentsByTargetIdAsync(
        IReadOnlyList<Guid> keys,
        ICatalogDependentReadStore store,
        CancellationToken cancellationToken)
    {
        var dependents = await store.GetDependentsAsync(keys, cancellationToken);

        return dependents
            .SelectMany(entry => entry.Value)
            .ToLookup(dependent => dependent.TargetId);
    }

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>> GetDependencyReadsByComponentIdAsync(
        IReadOnlyList<Guid> keys,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListComponentDependencyReadsQuery, IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>>(
            new ListComponentDependencyReadsQuery(keys), cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>> GetDependencyReadsByResourceIdAsync(
        IReadOnlyList<Guid> keys,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListResourceDependencyReadsQuery, IReadOnlyDictionary<Guid, IReadOnlyList<DependencyReadDto>>>(
            new ListResourceDependencyReadsQuery(keys), cancellationToken);
}
