using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

internal sealed class DocumentationReadStore(OrchestratorDbContext context) : IDocumentationReadStore
{
    public async Task<IReadOnlyDictionary<Guid, DocumentationModel>> GetBySubjectIdsAsync(
        IReadOnlyList<Guid> subjectIds,
        CancellationToken ct = default)
    {
        var found = await context.Documentation.AsNoTracking()
            .Where(documentation => subjectIds.Contains(documentation.Subject.Id))
            .ToListAsync(ct);

        return found.ToDictionary(documentation => documentation.Subject.Id, Map);
    }

    internal static DocumentationModel Map(Documentation documentation) => new(
        documentation.Id,
        documentation.Subject.Id,
        documentation.Source is { } source ? Map(source) : null,
        documentation.Snapshot is { } snapshot
            ? new DocumentationSnapshotModel(
                snapshot.Commit,
                snapshot.ReadAt,
                Map(snapshot.Source),
                [.. snapshot.Pages.Select(page => new DocumentationPageModel(page.Path, page.Title ?? page.Path))])
            : null,
        documentation.LastFailure is { } failure
            ? new DocumentationFailureModel(failure.Message, failure.FailedAt, Map(failure.Source))
            : null,
        documentation.IsReading);

    private static DocumentationSourceModel Map(DocumentationSource source) =>
        new(source.Repository, source.Ref, source.Folder, RepositoryLinks.FolderUrl(source));
}
