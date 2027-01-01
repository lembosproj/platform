using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Catalog.Docs;

/// <summary>One page of an entity's documentation as its team wrote it, with what it takes to cite it.</summary>
/// <param name="SubjectType">The entity's type: <c>component</c>, <c>api</c>, <c>blueprint</c> and the rest.</param>
/// <param name="SubjectName">The entity's qualified name.</param>
/// <param name="Path">The page's path in the entity's documentation.</param>
/// <param name="Markdown">The page's Markdown, unchanged. Its links are relative to the page.</param>
/// <param name="Commit">The commit it was read at.</param>
/// <param name="ReadAt">When it was read from the repository.</param>
public sealed record DocumentationPageTextModel(
    string SubjectType,
    Guid SubjectId,
    string SubjectName,
    string Path,
    string Title,
    string Markdown,
    string Commit,
    DateTimeOffset ReadAt);

/// <summary>Reads the Markdown of a snapshot's pages.</summary>
public interface IDocumentationPageReader
{
    /// <param name="subjectTypes">The types of entity whose documentation the reader may read.</param>
    /// <param name="path">The page's path in the folder; null for the folder's first page.</param>
    /// <returns>Null where the reader may not read the entity, or it has no such page.</returns>
    Task<DocumentationPageTextModel?> ReadAsync(
        Guid subjectId,
        IReadOnlyCollection<string> subjectTypes,
        string? path,
        CancellationToken ct = default);
}

/// <summary>
/// One page of an entity's documentation as Markdown, for a tool that reads rather than renders it. Null where the
/// entity has no such page, or is one the reader may not read.
/// </summary>
/// <remarks>
/// Under reading components and then held to the entity's own read permission, as <see cref="SearchDocumentationQuery"/>
/// is: what search finds, this opens.
/// </remarks>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetDocumentationPageTextQuery(Guid SubjectId, string? Path = null)
    : IQuery<GetDocumentationPageTextQuery, DocumentationPageTextModel?>;

internal sealed class GetDocumentationPageTextQueryHandler(IDocumentationPageReader pages, ICurrentPrincipal principal)
    : IRequestHandler<GetDocumentationPageTextQuery, ValueTask<DocumentationPageTextModel?>>
{
    public async ValueTask<DocumentationPageTextModel?> Handle(
        GetDocumentationPageTextQuery request,
        CancellationToken cancellationToken) =>
        await pages.ReadAsync(
            request.SubjectId, SearchDocumentationQueryHandler.ReadableBy(principal), request.Path, cancellationToken);
}
