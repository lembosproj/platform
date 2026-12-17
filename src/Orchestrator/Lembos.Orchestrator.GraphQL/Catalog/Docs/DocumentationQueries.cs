using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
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

    /// <summary>
    /// Searches all the documentation the caller may read, best match first. Each match names the entity, the page, the
    /// heading it is under and the line it matched.
    /// </summary>
    /// <param name="text">Words to find, a "quoted phrase", or -a word to leave out.</param>
    [Operation<SearchDocumentationQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<DocumentationMatchModel>> SearchDocumentationAsync(
        string text,
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var page = await mediator.SendAsync<SearchDocumentationQuery, Page<DocumentationMatchModel>>(
            new SearchDocumentationQuery(text, paging), cancellationToken);

        return new PageConnection<DocumentationMatchModel>(page);
    }
}
