using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

namespace Lembos.Orchestrator.Application.Catalog.Docs;

/// <summary>Where a match's words are in its excerpt, to be marked.</summary>
public sealed record DocumentationMatchMark(int Start, int Length);

/// <summary>A place in the documentation that matched a search: the entity, the page, the heading, and the words.</summary>
/// <param name="SubjectType">The documented entity's type: <c>component</c>, <c>api</c>, <c>blueprint</c> and the rest.</param>
/// <param name="SubjectName">The entity's qualified name.</param>
/// <param name="Path">The page's path, which opens it.</param>
/// <param name="Heading">The heading the match is under; null for the text before the page's first heading.</param>
/// <param name="Anchor">The heading's id on the rendered page, which opens the page at it.</param>
/// <param name="Excerpt">
/// The line the match is in, cut to a sentence or two around it. Null when its page could not be read from the store:
/// the database keeps no text to show instead (ADR021).
/// </param>
/// <param name="Marks">Where the search's words are in the excerpt.</param>
public sealed record DocumentationMatchModel(
    Guid Id,
    string SubjectType,
    Guid SubjectId,
    string SubjectName,
    string Path,
    string PageTitle,
    string? Heading,
    string? Anchor,
    string? Excerpt,
    IReadOnlyList<DocumentationMatchMark> Marks);

/// <summary>
/// The language the documentation is searched in: the Postgres text search configuration that stems its words and
/// drops its stop words (ADR021). The installation's setting, <c>platform:documentation:searchLanguage</c>.
/// </summary>
/// <remarks>
/// <c>simple</c> stems nothing and drops nothing, for documentation in several languages or in one Postgres has no
/// configuration for: a word is then found only as it is written.
/// </remarks>
public sealed record DocumentationSearchLanguage
{
    /// <summary>The configurations every Postgres the platform supports has built in.</summary>
    public static readonly IReadOnlyList<string> Known =
    [
        "simple", "arabic", "armenian", "basque", "catalan", "danish", "dutch", "english", "finnish", "french",
        "german", "greek", "hindi", "hungarian", "indonesian", "irish", "italian", "lithuanian", "nepali", "norwegian",
        "portuguese", "romanian", "russian", "serbian", "spanish", "swedish", "tamil", "turkish", "yiddish"
    ];

    public static readonly DocumentationSearchLanguage Default = new("english");

    public string Name { get; }

    public DocumentationSearchLanguage(string name)
    {
        var known = Known.FirstOrDefault(language => language.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase));
        Name = known ?? throw new ArgumentException(
            $"'{name}' is not a language documentation can be searched in. Expected one of: {string.Join(", ", Known)}.",
            nameof(name));
    }
}

/// <summary>The search index of the documentation shown now: a row per section of each page (ADR021).</summary>
/// <remarks>
/// Written in the same unit of work as the snapshot it is taken from, so the index never names pages that are not
/// shown. Its rows are no aggregate: they are written whole from the snapshot, and read only by search.
/// </remarks>
public interface IDocumentationIndex
{
    /// <summary>Replaces the documentation's rows with the sections of its snapshot's pages, read from the store.</summary>
    Task IndexAsync(Documentation documentation, CancellationToken ct = default);

    /// <summary>Removes the documentation's rows, once nothing is shown.</summary>
    Task RemoveAsync(Guid documentationId, CancellationToken ct = default);

    /// <summary>
    /// Indexes every snapshot read before search was built, which has none: once, on start, from the store, with no
    /// source read again. Returns how many it indexed.
    /// </summary>
    Task<int> IndexMissingAsync(CancellationToken ct = default);

    /// <summary>
    /// Removes every row indexed in another language than the one set now, at once. On start, after the setting
    /// changed, before <see cref="IndexMissingAsync"/>, which then indexes that documentation again from the store,
    /// with no repository read again. Returns how many rows it removed.
    /// </summary>
    Task<int> UseLanguageAsync(CancellationToken ct = default);
}

/// <summary>Searches the index, as far as the reader may read.</summary>
public interface IDocumentationSearch
{
    /// <param name="subjectTypes">The types of entity whose documentation the reader may read.</param>
    Task<Page<DocumentationMatchModel>> SearchAsync(
        string text,
        IReadOnlyCollection<string> subjectTypes,
        PagingArguments paging,
        CancellationToken ct = default);
}

/// <summary>
/// Searches all the documentation the reader may read, best match first. A match names the entity, the page, the
/// heading and the line it matched, and opens the page at the heading.
/// </summary>
/// <remarks>
/// Under reading components, which every role a person holds that reads the catalog grants, because a query declares
/// one permission. Each match is held to its own entity's read permission besides, so a blueprint's documentation is
/// found only by a reader of blueprints (ADR006, ADR021).
/// </remarks>
/// <param name="Text">What to search for: words, a "quoted phrase", or -a word to leave out.</param>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record SearchDocumentationQuery(string Text, PagingArguments Paging)
    : IQuery<SearchDocumentationQuery, Page<DocumentationMatchModel>>;

internal sealed class SearchDocumentationQueryHandler(IDocumentationSearch search, ICurrentPrincipal principal)
    : IRequestHandler<SearchDocumentationQuery, ValueTask<Page<DocumentationMatchModel>>>
{
    public async ValueTask<Page<DocumentationMatchModel>> Handle(
        SearchDocumentationQuery request,
        CancellationToken cancellationToken)
    {
        string[] readable =
        [
            .. Documentation.SubjectTypes.Where(type =>
                EntityReadPermissions.For(type) is { } permission && principal.HasPermission(Permission.Parse(permission)))
        ];

        return await search.SearchAsync(request.Text.Trim(), readable, request.Paging, cancellationToken);
    }
}
