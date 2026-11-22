using Lembos.Orchestrator.Application.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

internal static class BlueprintDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, BlueprintModel>> GetBlueprintByIdAsync(
        IReadOnlyList<Guid> keys,
        IBlueprintReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, BlueprintVersionDto>> GetVersionsByBlueprintIdAsync(
        IReadOnlyList<Guid> keys,
        IBlueprintReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetVersionsForBlueprintsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, string>> GetBlueprintVersionTagByIdAsync(
        IReadOnlyList<Guid> keys,
        IBlueprintReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetVersionTagsAsync(keys, cancellationToken);

    /// <summary>How many subjects use each blueprint version in their version in force.</summary>
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, int>> GetSubjectsUsingBlueprintVersionAsync(
        IReadOnlyList<Guid> keys,
        IBlueprintReadStore store,
        CancellationToken cancellationToken) =>
        await store.CountSubjectsUsingAsync(keys, cancellationToken);
}
