using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Catalog;

internal sealed class DocumentationRepository(OrchestratorDbContext context) : IDocumentationRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Documentation Add(Documentation documentation) => context.Documentation.Add(documentation).Entity;

    public void Update(Documentation documentation) => context.Documentation.Update(documentation);

    public Task<Documentation?> GetBySubjectAsync(EntityRef subject, CancellationToken ct = default) =>
        context.Documentation.FirstOrDefaultAsync(
            documentation => documentation.Subject.Id == subject.Id && documentation.Subject.Type == subject.Type, ct);

    public Task<Documentation?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        context.Documentation.FirstOrDefaultAsync(documentation => documentation.Id == id, ct);

    public async Task<IReadOnlyList<Documentation>> GetTouchedByAsync(DocumentationPush push, CancellationToken ct = default)
    {
        var refs = push.RefSpellings;

        // Only the sources are loaded here: most are on main, so this finds many rows, and each snapshot can hold a long
        // list of files.
        var onTheRef = await context.Documentation
            .AsNoTracking()
            .Where(documentation => documentation.Source != null && refs.Contains(documentation.Source.Ref))
            .Select(documentation => new
            {
                documentation.Id,
                documentation.Source!.Repository,
                documentation.Source.Ref,
                documentation.Source.Folder
            })
            .ToListAsync(ct);

        var touched = onTheRef
            .Where(row => push.Touches(new DocumentationSource(row.Repository, row.Ref, row.Folder)))
            .Select(row => row.Id)
            .ToList();

        return touched.Count == 0
            ? []
            : await context.Documentation.Where(documentation => touched.Contains(documentation.Id)).ToListAsync(ct);
    }
}
