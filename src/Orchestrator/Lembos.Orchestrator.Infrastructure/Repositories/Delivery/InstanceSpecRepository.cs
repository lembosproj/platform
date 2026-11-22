using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Delivery;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Delivery;

internal sealed class InstanceSpecRepository(OrchestratorDbContext context) : IInstanceSpecRepository
{
    public IUnitOfWork UnitOfWork => context;

    public InstanceSpec Add(InstanceSpec spec) => context.InstanceSpecs.Add(spec).Entity;

    public void Update(InstanceSpec spec) => context.InstanceSpecs.Update(spec);

    // Input values come with the versions, because publishing a draft has to see them: they are
    // what the blueprint check reads, and a lazily-absent collection would read as "supplies
    // nothing" — which passes every rule rather than failing loudly.
    public Task<InstanceSpec?> GetAsync(Guid id, CancellationToken ct = default) =>
        WithVersions().FirstOrDefaultAsync(spec => spec.Id == id, ct);

    // Either type of subject: a spec serves a component or a resource, and an id names one catalogue
    // entry whichever it is. Matching only the component form made every resource's spec unfindable.
    public Task<InstanceSpec?> GetBySubjectIdAsync(Guid subjectId, CancellationToken ct = default)
    {
        var componentRef = EntityRef.To(CatalogEntityTypes.Component, subjectId);
        var resourceRef = EntityRef.To(CatalogEntityTypes.Resource, subjectId);

        return WithVersions().FirstOrDefaultAsync(
            spec => spec.SubjectRef == componentRef || spec.SubjectRef == resourceRef, ct);
    }

    public async Task<IReadOnlyList<InstanceSpec>> ListWithReleaseGraphsAsync(CancellationToken ct = default) =>
        await WithVersions()
            .Where(spec => spec.Versions.Any(version => version.ReleaseGraph != null))
            .ToListAsync(ct);

    public Task<InstanceSpecVersion?> GetVersionByIdAsync(Guid versionId, CancellationToken ct = default) =>
        context.InstanceSpecVersions
            .Include(version => version.InputValues)
            .FirstOrDefaultAsync(version => version.Id == versionId, ct);

    /// <remarks>
    /// Starts from the input values, not from the specs. The target column is indexed, so this looks up the few rows
    /// that reference the entry instead of walking every spec version. That is why a reference is stored decomposed.
    /// </remarks>
    public async Task<IReadOnlyList<SpecVersionReference>> ListInServiceReferencesToAsync(
        EntityRef target,
        CancellationToken ct = default)
    {
        // No DbSet of its own: an input value is reachable only through the version that owns
        // it, and giving it a root would invite loading one without knowing which version it is for.
        var rows = await context.Set<InputValue>()
            .AsNoTracking()
            .Where(value => EF.Property<EntityRef?>(value, InstanceSpecInputValueConfiguration.ReferenceTarget) == target)
            .Join(
                context.InstanceSpecVersions.AsNoTracking()
                    .Where(version => version.Status == VersionStatus.Published
                                      || version.Status == VersionStatus.Deprecated),
                value => value.OwnerVersionId,
                version => version.Id,
                (value, version) => new
                {
                    Path = EF.Property<string?>(value, InstanceSpecInputValueConfiguration.ReferencePath)!,
                    version
                })
            .Join(
                context.InstanceSpecs.AsNoTracking(),
                row => row.version.OwnerEntityId,
                spec => spec.Id,
                (row, spec) => new { row.Path, row.version, spec.SubjectRef })
            .ToListAsync(ct);

        if (rows.Count == 0)
            return [];

        // Named after the component, because "version 1.4.0" on its own does not tell anyone which
        // thing to go and look at. One query for the lot rather than one per row.
        var subjectIds = rows.Select(row => row.SubjectRef.Id).Distinct().ToList();
        var names = await context.Components.AsNoTracking()
            .Where(component => subjectIds.Contains(component.Id))
            .ToDictionaryAsync(component => component.Id, component => component.Name.ToString(), ct);

        return
        [
            .. rows
                .GroupBy(row => row.version.Id)
                .Select(group =>
                {
                    var first = group.First();
                    var componentId = first.SubjectRef.Id;

                    return new SpecVersionReference(
                        group.Key,
                        first.version.VersionTag,
                        first.version.Status.ToString(),
                        componentId,
                        names.GetValueOrDefault(componentId, componentId.ToString()),
                        [.. group.Select(row => row.Path).Distinct(StringComparer.Ordinal)
                            .Order(StringComparer.Ordinal)]);
                })
                .OrderBy(reference => reference.SubjectQualifiedName, StringComparer.Ordinal)
                .ThenBy(reference => reference.VersionTag, StringComparer.Ordinal)
        ];
    }

    private IQueryable<InstanceSpec> WithVersions() =>
        context.InstanceSpecs
            .Include(spec => spec.Versions)
            .ThenInclude(version => version.InputValues);
}
