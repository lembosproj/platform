using Lembos.Orchestrator.Application.Catalog.Apis;

namespace Lembos.Orchestrator.GraphQL.Catalog.Apis;

/// <remarks>
/// Spec versions are an unbounded collection, so they are loaded here rather than carried on <c>ApiModel</c>
/// (see ADR009).
/// </remarks>
internal static class ApiDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, ApiModel>> GetApiByIdAsync(
        IReadOnlyList<Guid> keys,
        IApiReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, ApiSpecVersionDto>> GetSpecVersionsByApiIdAsync(
        IReadOnlyList<Guid> keys,
        IApiReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetSpecVersionsForApisAsync(keys, cancellationToken);
}
