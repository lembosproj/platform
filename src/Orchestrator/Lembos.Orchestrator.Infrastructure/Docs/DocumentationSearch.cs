using System.Collections.Concurrent;
using System.Text;
using GreenDonut.Data;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>
/// Searches the index with the database's full-text search: Postgres's, over a <c>tsvector</c> of each section's
/// heading, page title and text, in the installation's search language (ADR021).
/// </summary>
/// <remarks>
/// <para>
/// <b>Ranked, so paged in memory.</b> A match's place is its rank, which no column holds, so the best
/// <see cref="MaxMatches"/> are read and paged by rank and id, as a cursor needs.
/// </para>
/// <para>
/// <b>The line comes from the store.</b> The database keeps no text, so the page of each match returned is read from
/// the encrypted store once, a few at a time, and only for the page of results asked for. A page the store does not
/// have, or cannot open, gives a match with no line rather than a failed search.
/// </para>
/// <para>
/// <b>Anywhere but Postgres,</b> the tests' SQLite, each word is matched as text, and the rank is how often the words
/// occur. What a match is then shown as — the line, the marks — is worked out here, the same way for both.
/// </para>
/// </remarks>
internal sealed class DocumentationSearch(
    OrchestratorDbContext context,
    DocumentationSearchLanguage language,
    IDocumentationStore store,
    ILogger<DocumentationSearch> logger) : IDocumentationSearch
{
    /// <summary>How many of the best matches a search reads. More is a search to make narrower.</summary>
    internal const int MaxMatches = 500;

    /// <summary>How many pages one search reads from the store at the same time.</summary>
    private const int StoreReads = 8;

    private sealed record PageKey(Guid DocumentationId, Guid ReadId, int PageIndex);

    private sealed record Ranked(Guid Id, float Rank);

    private sealed record Key(float Rank, Guid Id);

    private sealed class Order : IComparer<Key>
    {
        public static readonly Order Instance = new();

        public int Compare(Key? x, Key? y) =>
            x!.Rank != y!.Rank ? y.Rank.CompareTo(x.Rank) : x.Id.CompareTo(y.Id);
    }

    public async Task<Page<DocumentationMatchModel>> SearchAsync(
        string text,
        IReadOnlyCollection<string> subjectTypes,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var terms = DocumentationExcerpts.TermsOf(text);

        if (terms.Count == 0 || subjectTypes.Count == 0)
            return Array.Empty<(Key, DocumentationMatchModel)>().ToKeysetPage(match => match.Item1, Order.Instance, paging)
                .MapItems(paging, match => match.Item2);

        var ranked = context.Database.IsNpgsql()
            ? await FullTextAsync(text, subjectTypes, ct)
            : await TextAsync(terms, subjectTypes, ct);

        var ids = ranked.Select(hit => hit.Id).ToList();
        var rows = await context.Set<DocumentationSection>().AsNoTracking()
            .Where(section => ids.Contains(section.Id))
            .ToDictionaryAsync(section => section.Id, ct);

        var page = ranked
            .Where(hit => rows.ContainsKey(hit.Id))
            .Select(hit => (Key: new Key(hit.Rank, hit.Id), Row: rows[hit.Id]))
            .ToKeysetPage(match => match.Key, Order.Instance, paging);

        var shown = page.Items.Select(match => match.Row).ToList();
        var names = await NamesAsync([.. shown.Select(row => (row.SubjectType, row.SubjectId)).Distinct()], ct);
        var texts = await TextsAsync(shown, ct);

        return page.MapItems(paging, match =>
        {
            var row = match.Row;
            (string? Excerpt, IReadOnlyList<DocumentationMatchMark> Marks) shown = texts.TryGetValue(row.Id, out var text)
                ? DocumentationExcerpts.Of(text, terms)
                : (null, []);

            return new DocumentationMatchModel(
                row.Id, row.SubjectType, row.SubjectId, names.GetValueOrDefault(row.SubjectId) ?? row.SubjectType,
                row.Path, row.PageTitle, row.Heading, row.Anchor, shown.Excerpt, shown.Marks);
        });
    }

    /// <summary>Each section's text, by its id, read from its page in the store: each page once.</summary>
    private async Task<Dictionary<Guid, string>> TextsAsync(IReadOnlyList<DocumentationSection> rows, CancellationToken ct)
    {
        var pages = new ConcurrentDictionary<PageKey, IReadOnlyList<MarkdownSection>>();

        await Parallel.ForEachAsync(
            rows.Select(row => new PageKey(row.DocumentationId, row.ReadId, row.PageIndex)).Distinct(),
            new ParallelOptions { MaxDegreeOfParallelism = StoreReads, CancellationToken = ct },
            async (key, token) =>
            {
                try
                {
                    if (await store.ReadAsync(key.DocumentationId, key.ReadId, key.PageIndex, token) is { } content)
                        pages[key] = MarkdownSections.Of(Encoding.UTF8.GetString(content).TrimStart('\uFEFF'));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    logger.LogWarning(error, "The page {Page} of {Documentation} could not be read for a search's line.",
                        key.PageIndex, key.DocumentationId);
                }
            });

        Dictionary<Guid, string> texts = [];

        foreach (var row in rows)
        {
            if (pages.TryGetValue(new PageKey(row.DocumentationId, row.ReadId, row.PageIndex), out var sections)
                && row.Order < sections.Count)
            {
                texts[row.Id] = sections[row.Order].Text;
            }
        }

        return texts;
    }

    private async Task<List<Ranked>> FullTextAsync(string text, IReadOnlyCollection<string> subjectTypes, CancellationToken ct)
    {
        var types = subjectTypes.ToArray();
        var configuration = language.Name;

        // The words are read in the language the rows were indexed in, which is the one set now: a row of another is
        // left out until the start that moves it, rather than matched by words it was not indexed with.
        return await context.Database.SqlQuery<Ranked>($"""
            SELECT "Id", ts_rank("Search", websearch_to_tsquery({configuration}::regconfig, {text})) AS "Rank"
            FROM "DocumentationSections"
            WHERE "Search" @@ websearch_to_tsquery({configuration}::regconfig, {text})
              AND "SubjectType" = ANY({types})
              AND "Language" = {configuration}
            ORDER BY "Rank" DESC, "Id"
            LIMIT {MaxMatches}
            """).ToListAsync(ct);
    }

    private async Task<List<Ranked>> TextAsync(IReadOnlyList<string> terms, IReadOnlyCollection<string> subjectTypes, CancellationToken ct)
    {
        var query = context.Set<DocumentationSection>().AsNoTracking().Where(row => subjectTypes.Contains(row.SubjectType));

        foreach (var term in terms)
        {
            var like = $"%{term}%";
            query = query.Where(row =>
                (row.IndexedText != null && EF.Functions.Like(row.IndexedText, like))
                || EF.Functions.Like(row.PageTitle, like)
                || (row.Heading != null && EF.Functions.Like(row.Heading, like)));
        }

        var found = await query.Select(row => new { row.Id, row.PageTitle, row.Heading, row.IndexedText }).ToListAsync(ct);

        return
        [
            .. found
                .Select(row => new Ranked(row.Id, terms.Sum(term =>
                    DocumentationExcerpts.Occurrences($"{row.Heading} {row.PageTitle} {row.IndexedText}", term))))
                .OrderByDescending(hit => hit.Rank)
                .ThenBy(hit => hit.Id)
                .Take(MaxMatches)
        ];
    }

    /// <summary>Each entity's qualified name, by its id, read from the table of its type.</summary>
    private async Task<Dictionary<Guid, string>> NamesAsync(IReadOnlyList<(string Type, Guid Id)> subjects, CancellationToken ct)
    {
        Dictionary<Guid, string> names = [];

        foreach (var type in subjects.Select(subject => subject.Type).Distinct())
        {
            var ids = subjects.Where(subject => subject.Type == type).Select(subject => subject.Id).ToList();

            var found = type switch
            {
                CatalogEntityTypes.BusinessDomain => await context.BusinessDomains.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.SoftwareSystem => await context.SoftwareSystems.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.Component => await context.Components.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.Api => await context.Apis.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                CatalogEntityTypes.Resource => await context.Resources.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                InfrastructureEntityTypes.Blueprint => await context.Blueprints.AsNoTracking()
                    .Where(entity => ids.Contains(entity.Id)).Select(entity => new { entity.Id, entity.Name }).ToListAsync(ct),
                _ => []
            };

            foreach (var entity in found)
                names[entity.Id] = entity.Name.ToString();
        }

        return names;
    }
}
