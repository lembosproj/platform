using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

internal sealed class SourceInterfaceRepository(OrchestratorDbContext context) : ISourceInterfaceRepository
{
    public IUnitOfWork UnitOfWork => context;

    public SourceInterface Add(SourceInterface observation) => context.SourceInterfaces.Add(observation).Entity;

    public void Update(SourceInterface observation) => context.SourceInterfaces.Update(observation);

    public Task<SourceInterface?> GetAsync(Guid blueprintVersionId, EnvironmentLevel? level, CancellationToken ct = default) =>
        context.SourceInterfaces.FirstOrDefaultAsync(
            observation => observation.BlueprintVersionId == blueprintVersionId && observation.Level == level, ct);

    public Task<SourceInterface?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        context.SourceInterfaces.FirstOrDefaultAsync(observation => observation.Id == id, ct);

    public async Task<IReadOnlyList<Guid>> ListIdsOfVersionsAsync(IReadOnlyCollection<Guid> versionIds, CancellationToken ct = default) =>
        await context.SourceInterfaces.AsNoTracking()
            .Where(observation => versionIds.Contains(observation.BlueprintVersionId))
            .Select(observation => observation.Id)
            .ToListAsync(ct);
}
