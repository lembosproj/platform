using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

internal sealed class BlueprintRepository(OrchestratorDbContext context) : IBlueprintRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Blueprint Add(Blueprint blueprint) => context.Blueprints.Add(blueprint).Entity;

    public void Update(Blueprint blueprint) => context.Blueprints.Update(blueprint);

    // Versions come with the root: publishing one has to see the existing tags to reject a duplicate, and
    // LatestRunnable is computed over the whole set.
    public Task<Blueprint?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Blueprints.Include(blueprint => blueprint.Versions)
            .FirstOrDefaultAsync(blueprint => blueprint.Id == id, ct);

    public Task<Blueprint?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default) =>
        context.Blueprints.Include(blueprint => blueprint.Versions)
            .FirstOrDefaultAsync(
                blueprint => blueprint.Name.Namespace == name.Namespace && blueprint.Name.Name == name.Name, ct);

    public Task<BlueprintVersion?> GetVersionByIdAsync(Guid versionId, CancellationToken ct = default) =>
        context.BlueprintVersions.FirstOrDefaultAsync(version => version.Id == versionId, ct);

    public async Task<IReadOnlyList<BlueprintVersion>> GetVersionsFetchedFromHostAsync(
        BlueprintArtifactSourceType sourceType,
        string host,
        int take,
        CancellationToken ct = default)
    {
        // A version's sources are read off its tools, each one column read whole, so they are matched here
        // rather than in SQL — the slot level's as much as the version's own. Ordered here too: SQLite cannot order by
        // a DateTimeOffset.
        var versions = await context.BlueprintVersions.ToListAsync(ct);

        return
        [
            .. versions
                .Where(version => new[] { version.Tool.Source, version.ToolAt(EnvironmentLevel.Slot)?.Source }.Any(source =>
                    source is not null && source.Type == sourceType && source.Address.Contains(host)))
                .OrderByDescending(version => version.CreatedAt)
                .Take(take)
        ];
    }

    public async Task<IReadOnlyList<Blueprint>> GetActiveByTypeAsync(
        BlueprintType type,
        CancellationToken ct = default) =>
        await context.Blueprints
            .Include(blueprint => blueprint.Versions)
            .Where(blueprint => blueprint.Type == type && blueprint.Status == BlueprintStatus.Active)
            .OrderBy(blueprint => blueprint.Name.Namespace).ThenBy(blueprint => blueprint.Name.Name)
            .ToListAsync(ct);

    /// <summary>The prober's work list: drafts cannot be pinned yet, withdrawn versions are not handed out.</summary>
    public async Task<IReadOnlyList<BlueprintVersion>> GetPublishedVersionsNeedingAvailabilityCheckAsync(
        DateTimeOffset staleBefore,
        CancellationToken ct = default) =>
        await context.BlueprintVersions
            .Where(version => version.Status == VersionStatus.Published
                && (version.AvailabilityCheckedAt == null || version.AvailabilityCheckedAt < staleBefore))
            .OrderBy(version => version.AvailabilityCheckedAt)
            .ToListAsync(ct);
}
