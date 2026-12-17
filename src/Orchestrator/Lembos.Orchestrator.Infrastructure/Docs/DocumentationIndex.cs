using System.Text;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>Writes the search index from a snapshot's pages, which the store keeps (ADR021).</summary>
/// <remarks>
/// Tracked, not executed at once, so the rows are saved with the snapshot or not at all: an index of a read that was
/// not taken would name pages nobody can open.
/// </remarks>
internal sealed class DocumentationIndex(
    OrchestratorDbContext context,
    IDocumentationStore store,
    DocumentationSearchLanguage language,
    ILogger<DocumentationIndex> logger) : IDocumentationIndex
{
    public async Task IndexAsync(Documentation documentation, CancellationToken ct = default)
    {
        await RemoveAsync(documentation.Id, ct);

        if (documentation.Snapshot is not { } snapshot)
            return;

        foreach (var page in snapshot.Pages)
        {
            if (await store.ReadAsync(documentation.Id, snapshot.ReadId, page.Index, ct) is not { } content)
            {
                logger.LogWarning("The page {Path} of {Documentation} is not in the store, so it is not searched.",
                    page.Path, documentation.Id);
                continue;
            }

            var sections = MarkdownSections.Of(Encoding.UTF8.GetString(content).TrimStart('﻿'));

            context.Set<DocumentationSection>().AddRange(sections.Select((section, order) => new DocumentationSection
            {
                DocumentationId = documentation.Id,
                SubjectType = documentation.Subject.Type,
                SubjectId = documentation.Subject.Id,
                ReadId = snapshot.ReadId,
                Path = page.Path,
                PageTitle = page.Title ?? page.Path,
                Heading = section.Heading,
                Anchor = section.Anchor,
                PageIndex = page.Index,
                Order = order,
                IndexedText = section.Text,
                Language = language.Name
            }));
        }
    }

    public async Task RemoveAsync(Guid documentationId, CancellationToken ct = default)
    {
        var rows = await context.Set<DocumentationSection>()
            .Where(section => section.DocumentationId == documentationId)
            .ToListAsync(ct);

        context.Set<DocumentationSection>().RemoveRange(rows);
    }

    public async Task<int> IndexMissingAsync(CancellationToken ct = default)
    {
        var missing = await context.Documentation
            .Where(documentation => documentation.Snapshot != null)
            .Where(documentation => !context.Set<DocumentationSection>()
                .Any(section => section.DocumentationId == documentation.Id))
            .ToListAsync(ct);

        foreach (var documentation in missing)
            await IndexAsync(documentation, ct);

        return missing.Count;
    }

    public Task<int> UseLanguageAsync(CancellationToken ct = default) =>
        context.Set<DocumentationSection>()
            .Where(section => section.Language != language.Name)
            .ExecuteDeleteAsync(ct);
}
