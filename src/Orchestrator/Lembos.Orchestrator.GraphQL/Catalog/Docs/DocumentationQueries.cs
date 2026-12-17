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
    /// Searches the documentation the caller may read, best match first: all of it, or one entity's. Each match names
    /// the page, the heading it is under, the line it matched, and every entity that shows the page.
    /// </summary>
    /// <param name="text">Words to find, a "quoted phrase", or -a word to leave out.</param>
    /// <param name="subjectId">The entity whose documentation alone is searched; all of it when left out.</param>
    [Operation<SearchDocumentationQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<DocumentationMatchModel>> SearchDocumentationAsync(
        string text,
        Guid? subjectId,
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var page = await mediator.SendAsync<SearchDocumentationQuery, Page<DocumentationMatchModel>>(
            new SearchDocumentationQuery(text, subjectId, paging), cancellationToken);

        return new PageConnection<DocumentationMatchModel>(page);
    }
}
