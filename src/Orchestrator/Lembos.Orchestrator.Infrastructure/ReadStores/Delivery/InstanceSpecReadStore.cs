using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

internal sealed class InstanceSpecReadStore(OrchestratorDbContext context) : IInstanceSpecReadStore
{
    public async Task<InstanceSpecModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(spec => spec.Id == id, ct));

    public async Task<InstanceSpecModel?> GetForComponentAsync(
        Guid componentId,
        CancellationToken ct = default)
    {
        var componentRef = EntityRef.To(CatalogEntityTypes.Component, componentId);
        return Map(await Detailed().FirstOrDefaultAsync(spec => spec.SubjectRef == componentRef, ct));
    }

    public async Task<InstanceSpecModel?> GetForResourceAsync(
        Guid resourceId,
        CancellationToken ct = default)
    {
        var resourceRef = EntityRef.To(CatalogEntityTypes.Resource, resourceId);
        return Map(await Detailed().FirstOrDefaultAsync(spec => spec.SubjectRef == resourceRef, ct));
    }

    public async Task<IReadOnlyDictionary<Guid, InstanceSpecModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var specs = await Detailed().Where(spec => ids.Contains(spec.Id)).ToListAsync(ct);
        return specs.ToDictionary(spec => spec.Id, spec => Map(spec)!);
    }

    public async Task<ILookup<Guid, InstanceSpecVersionDto>> GetVersionsForInstanceSpecsAsync(
        IReadOnlyList<Guid> specIds,
        CancellationToken ct = default)
    {
        var specs = await context.InstanceSpecs.AsNoTracking()
            .Include(spec => spec.Versions).ThenInclude(version => version.InputValues)
            .Where(spec => specIds.Contains(spec.Id))
            .ToListAsync(ct);

        var environments = await EnvironmentsNamedAsync(specs.SelectMany(spec => spec.Versions), ct);
        var audit = await VersionAudits.ForAsync(context, specs.SelectMany(spec => spec.Versions), ct);

        return specs
            .SelectMany(spec => spec.Versions
                .OrderBy(version => version.VersionTag, StringComparer.Ordinal)
                .Select(version => (
                spec.Id,
                Version: version,
                // The effective version is the aggregate's decision, not a comparison anyone else reimplements.
                IsEffective: version.Id == spec.EffectiveVersion?.Id)))
            .ToLookup(row => row.Id, row => MapVersion(row.Version, environments, row.IsEffective) with
            {
                Audit = audit(row.Version)
            });
    }

    public async Task<IReadOnlyDictionary<Guid, InstanceSpecVersionDto>> GetVersionsByIdsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default)
    {
        var specs = await context.InstanceSpecs.AsNoTracking()
            .Include(spec => spec.Versions).ThenInclude(version => version.InputValues)
            .Where(spec => spec.Versions.Any(version => versionIds.Contains(version.Id)))
            .ToListAsync(ct);

        var asked = specs.SelectMany(spec => spec.Versions.Where(version => versionIds.Contains(version.Id))).ToList();
        var environments = await EnvironmentsNamedAsync(asked, ct);
        var audit = await VersionAudits.ForAsync(context, asked, ct);

        return specs
            .SelectMany(spec => spec.Versions
                .Where(version => versionIds.Contains(version.Id))
                .Select(version => MapVersion(version, environments, version.Id == spec.EffectiveVersion?.Id) with
                {
                    Audit = audit(version)
                }))
            .ToDictionary(version => version.Id);
    }

    /// <summary>
    /// The environments named by the intents of versions that declare no path. Their generated paths go through these
    /// environments. The domain decides the order they are walked in (<see cref="IntentReleasePath"/>).
    /// </summary>
    private async Task<PathEnvironments> EnvironmentsNamedAsync(
        IEnumerable<InstanceSpecVersion> versions,
        CancellationToken ct)
    {
        var ids = versions
            .Where(version => version.ReleaseGraph is null)
            .SelectMany(version => version.Intent?.Entries ?? [])
            .Select(entry => entry.EnvironmentRef.Id)
            .Distinct()
            .ToList();

        if (ids.Count == 0)
            return new PathEnvironments([]);

        return new PathEnvironments(
            await context.Environments.AsNoTracking().Where(environment => ids.Contains(environment.Id)).ToListAsync(ct));
    }

    private sealed record PathEnvironments(IReadOnlyList<DeliveryEnvironment> Environments);

    // No Include of Versions: versions are a batched field on the schema's InstanceSpec type, and the
    // effective version — the aggregate's decision, not a column — is a resolver over them.
    private IQueryable<InstanceSpec> Detailed() =>
        context.InstanceSpecs.AsNoTracking()
            .Include(spec => spec.CreatedBy)
            .Include(spec => spec.LastModifiedBy);

    private static InstanceSpecVersionDto MapVersion(
        InstanceSpecVersion version,
        PathEnvironments environments,
        bool isEffective = false) => new(
        version.Id,
        version.OwnerEntityId,
        version.VersionTag,
        version.Status,
        version.BlueprintVersionRef.Id,
        [.. version.InputValues.Select(InputValueProjection.Map)],
        version.ContentHash,
        version.IsResolvable,
        version.Description,
        isEffective,
        version.Intent is null
            ? null
            : [.. version.Intent.Entries.Select(entry => new PlacementIntentEntryDto(
                entry.EnvironmentRef.Id,
                entry.SlotNames,
                [.. entry.InputOverrides.Select(InputValueProjection.Map)],
                [.. entry.SlotOverrides.Select(pair => new SlotValuesDto(
                    pair.Key,
                    [.. pair.Value.Select(InputValueProjection.Map)],
                    [.. entry.RulesFor(pair.Key).Select(Rule)]))],
                entry.HasEnvironmentLayer,
                [.. entry.EnvironmentRules.Select(Rule)],
                entry.SlotRounds))],
        version.Retention is null
            ? null
            : new RetentionPolicyDto(
                version.Retention.DeletionProtected,
                version.Retention.OrphanGrace,
                version.Retention.SnapshotBeforeDecommission),
        version.ReleaseGraph is null ? null : ToDto(version.ReleaseGraph),
        (version.ReleaseGraph ?? IntentReleasePath.For(version.Intent, environments.Environments)) is { } path ? ToDto(path) : null);

    private static ReleaseGraphDto ToDto(ReleaseGraph graph) => new(
        [.. graph.Nodes.Select(node => new ReleaseNodeDto(node.Key, node.EnvironmentRef.Id))],
        [.. graph.Edges.Select(edge => new ReleaseEdgeDto(edge.FromKey, edge.ToKey))]);

    /// <summary>
    /// Hands the reader a dependency's parts, as they are stored, not a string such as
    /// <c>from:resource:accounts/customers-db:connection_string</c> that it would have to take apart again.
    /// </summary>
    private static InstanceSpecModel? Map(InstanceSpec? spec) =>
        spec is null ? null : new InstanceSpecModel(
            spec.Id,
            spec.SubjectRef.Id,
            spec.OwnerId,
            ReadStoreMapping.ToAudit(spec),
            spec.Type,
            spec.ReleasesSuspendedAt,
            spec.ReleasesSuspendedByUserId,
            spec.ReleaseSuspensionReason,
            spec.SuspendedEnvironmentIds,
            spec.SuspendedStages);

    private static InputMergeRuleDto Rule(InputMergeRule rule) => new(rule.InputName, rule.Mode.ToString(), rule.Key);
}
