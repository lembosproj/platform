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
}
