using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Docs;

[QueryType]
public static partial class DocumentationQueries
{
    /// <summary>What a documentation read checks out, and up to which limits; null once it is not the read running.</summary>
    [Operation<GetDocumentationReadQuery>]
    public static async Task<DocumentationReadModel?> GetDocumentationReadAsync(
        Guid documentationId,
        Guid readId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetDocumentationReadQuery, DocumentationReadModel?>(
            new GetDocumentationReadQuery(documentationId, readId), cancellationToken);
}
