using Lembos.Orchestrator.Application.Catalog.Docs;

namespace Lembos.Orchestrator.GraphQL.Catalog.Docs;

internal static class DocumentationDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, DocumentationModel>> GetDocumentationBySubjectIdAsync(
        IReadOnlyList<Guid> keys,
        IDocumentationReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetBySubjectIdsAsync(keys, cancellationToken);
}
