using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

internal sealed class ExecutionTargetRepository(OrchestratorDbContext context) : IExecutionTargetRepository
{
    public IUnitOfWork UnitOfWork => context;

    public ExecutionTarget Add(ExecutionTarget target) => context.ExecutionTargets.Add(target).Entity;

    public void Update(ExecutionTarget target) => context.ExecutionTargets.Update(target);

    public void Remove(ExecutionTarget target) => context.ExecutionTargets.Remove(target);

    public Task<ExecutionTarget?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.ExecutionTargets.FirstOrDefaultAsync(target => target.Id == id, ct);

    public async Task<ExecutionTarget?> GetGeneratedAsync(
        EntityRef? generatedBy,
        Guid environmentId,
        string? slotName,
        ExecutionTargetType type,
        Guid parentId,
        CancellationToken ct = default)
    {
        var parentRef = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, parentId);

        var candidates = await context.ExecutionTargets
            .Where(target => target.Generated!.EnvironmentId == environmentId
                             && target.Generated.SlotName == slotName
                             && target.Type == type
                             && target.Generated.Parent == parentRef)
            .ToListAsync(ct);

        // One per type per slot: only an environment's blueprint generates targets (ADR011), one of each type.
        return candidates.FirstOrDefault(target => generatedBy is null || target.Generated!.GeneratedBy == generatedBy);
    }

    public async Task<IReadOnlyList<ExecutionTarget>> GetGeneratedForEnvironmentAsync(
        Guid environmentId,
        CancellationToken ct = default) =>
        await context.ExecutionTargets
            .Where(target => target.Generated!.EnvironmentId == environmentId)
            .OrderBy(target => target.Generated!.SlotName)
            .ThenBy(target => target.Type)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ExecutionTarget>> GetGeneratedThroughAsync(
        Guid parentId,
        CancellationToken ct = default)
    {
        var parentRef = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, parentId);

        return await context.ExecutionTargets
            .Where(target => target.Generated!.Parent == parentRef)
            .OrderBy(target => target.Name.Namespace).ThenBy(target => target.Name.Name)
            .ToListAsync(ct);
    }

    public Task<ExecutionTarget?> GetByNameAsync(string name, CancellationToken ct = default)
    {
        if (!QualifiedName.TryParse(name, out var qualified))
            return Task.FromResult<ExecutionTarget?>(null);

        return context.ExecutionTargets.FirstOrDefaultAsync(
            target => target.Name.Namespace == qualified.Namespace && target.Name.Name == qualified.Name, ct);
    }

    public async Task<IReadOnlyList<ExecutionTarget>> GetByStatusAsync(
        ExecutionTargetStatus status,
        CancellationToken ct = default) =>
        await context.ExecutionTargets
            .Where(target => target.Status == status)
            .OrderBy(target => target.Name.Namespace).ThenBy(target => target.Name.Name)
            .ToListAsync(ct);
    public async Task<IReadOnlyList<ExecutionTarget>> GetNamingCredentialAsync(
        Guid credentialId,
        CancellationToken ct = default) =>
        await context.ExecutionTargets
            .Where(target => target.Registered!.CredentialId == credentialId)
            .OrderBy(target => target.Name.Namespace)
            .ThenBy(target => target.Name.Name)
            .ToListAsync(ct);

}
