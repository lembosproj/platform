using System.Text;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Docs;

internal sealed class DocumentationPageReader(OrchestratorDbContext context, IDocumentationStore store) : IDocumentationPageReader
{
    public async Task<DocumentationPageTextModel?> ReadAsync(
        Guid subjectId,
        IReadOnlyCollection<string> subjectTypes,
        string? path,
        CancellationToken ct = default)
    {
        var found = await context.Documentation.AsNoTracking()
            .FirstOrDefaultAsync(
                documentation => documentation.Subject.Id == subjectId && subjectTypes.Contains(documentation.Subject.Type),
                ct);

        if (found?.Snapshot is not { } snapshot
            || (path is null ? snapshot.FirstPage : snapshot.Find(path)) is not { IsPage: true } page)
            return null;

        var subject = found.Subject;
        var names = await DocumentationSubjectNameReader.OfAsync(context, [(subject.Type, subject.Id)], ct);

        if (!names.TryGetValue(subject.Id, out var name))
            return null;

        var content = await store.ReadAsync(found.Id, snapshot.ReadId, page.Index, ct)
                      ?? throw new OrchestratorDomainException(
                          $"The page {page.Path} is listed, and its content is no longer kept. Read the documentation again.");

        return new DocumentationPageTextModel(
            subject.Type, subject.Id, name, page.Path,
            page.Title ?? page.Path, Encoding.UTF8.GetString(content).TrimStart('\uFEFF'), snapshot.Commit, snapshot.ReadAt);
    }
}
