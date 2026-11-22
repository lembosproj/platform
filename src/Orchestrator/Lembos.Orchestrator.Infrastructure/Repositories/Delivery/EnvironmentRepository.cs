using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Delivery;

internal sealed class EnvironmentRepository(OrchestratorDbContext context) : IEnvironmentRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Environment Add(Environment environment) => context.Environments.Add(environment).Entity;

    public void Update(Environment environment) => context.Environments.Update(environment);

    // Versions come with the root: publishing one has to see the existing tags to reject a duplicate,
    // and every status transition is routed through the environment. Their input values need no
    // Include — unlike a spec version's, they are a serialised column on the version row rather than a
    // navigation, so they arrive with it.
    public Task<Environment?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Environments
            .Include(environment => environment.Versions)
            .FirstOrDefaultAsync(environment => environment.Id == id, ct);

    public Task<Environment?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.Environments
            .Include(environment => environment.Versions)
            .FirstOrDefaultAsync(
                environment => environment.Name.Namespace == name.Namespace && environment.Name.Name == name.Name, ct);

    public async Task<IReadOnlyList<Environment>> GetByStageAsync(
        EnvironmentStage stage,
        CancellationToken ct = default) =>
        await context.Environments
            .Include(environment => environment.Versions)
            .Where(environment => environment.Stage == stage)
            .OrderBy(environment => environment.Name.Namespace).ThenBy(environment => environment.Name.Name)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Environment>> GetByStatusAsync(
        EnvironmentStatus status,
        CancellationToken ct = default) =>
        await context.Environments
            .Include(environment => environment.Versions)
            .Where(environment => environment.Status == status)
            .OrderBy(environment => environment.Name.Namespace).ThenBy(environment => environment.Name.Name)
            .ToListAsync(ct);

    /// <summary>Every active environment, for the resolver to match placement rules against.</summary>
    /// <remarks>
    /// Not filtered by workload: <c>PlacementResolver</c> decides the match, and a filter here would be a second
    /// definition of it.
    /// </remarks>
    public async Task<IReadOnlyList<Environment>> GetActiveAsync(CancellationToken ct = default) =>
        await context.Environments
            .Include(environment => environment.Versions)
            .Where(environment => environment.Status == EnvironmentStatus.Active)
            .OrderBy(environment => environment.Name.Namespace).ThenBy(environment => environment.Name.Name)
            .ToListAsync(ct);

    /// <summary>
    /// Environments with any version that pins the blueprint version, which is what "may this version be withdrawn"
    /// asks. Not only the effective version counts, because a withdrawn blueprint version must still resolve for an
    /// instance that pins it.
    /// </summary>
    public async Task<IReadOnlyList<Environment>> GetUsingBlueprintVersionAsync(
        Guid blueprintVersionId,
        CancellationToken ct = default)
    {
        var versionRef = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersionId);

        return await context.Environments
            .Include(environment => environment.Versions)
            .Where(environment => environment.Versions
                .Any(version => version.BlueprintVersionRef == versionRef))
            .OrderBy(environment => environment.Name.Namespace).ThenBy(environment => environment.Name.Name)
            .ToListAsync(ct);
    }
}
