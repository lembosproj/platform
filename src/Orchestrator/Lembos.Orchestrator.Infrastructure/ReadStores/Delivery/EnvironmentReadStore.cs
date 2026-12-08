using GreenDonut.Data;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

internal sealed class EnvironmentReadStore(OrchestratorDbContext context) : IEnvironmentReadStore
{
    public async Task<EnvironmentModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(environment => environment.Id == id, ct));

    public async Task<EnvironmentModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            environment => environment.Name.Namespace == name.Namespace && environment.Name.Name == name.Name, ct));

    public async Task<PagedResult<EnvironmentModel>> ListAsync(
        ListEnvironmentsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var listed = Listed(query);

        var total = await listed.CountAsync(ct);
        var items = await listed.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<EnvironmentModel>([.. items.Select(item => Map(item)!)], page, pageSize, total);
    }

    public async Task<Page<EnvironmentModel>> ListPageAsync(
        ListEnvironmentsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, item => Map(item));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<DeliveryEnvironment> Listed(ListEnvironmentsQuery query)
    {
        var filtered = Detailed();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            filtered = filtered.Where(environment =>
                environment.Name.Name.Contains(term) ||
                environment.Name.Namespace.Contains(term) ||
                (environment.Description != null && environment.Description.Contains(term)));
        }

        if (Enum.TryParse<EnvironmentStatus>(query.Status, ignoreCase: true, out var status))
            filtered = filtered.Where(environment => environment.Status == status);
        if (Enum.TryParse<EnvironmentType>(query.Type, ignoreCase: true, out var type))
            filtered = filtered.Where(environment => environment.Type == type);
        if (EnvironmentStage.TryParse(query.Stage, out var stage))
            filtered = filtered.Where(environment => environment.Stage == stage);
        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            filtered = filtered.Where(environment => owners.Contains(environment.OwnerId));

        return filtered
            .OrderBy(environment => environment.Name.Namespace)
            .ThenBy(environment => environment.Name.Name)
            .ThenBy(environment => environment.Id);
    }

    public async Task<IReadOnlyDictionary<Guid, EnvironmentModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        if (ids is null or [])
            return new Dictionary<Guid, EnvironmentModel>();

        var items = await Detailed().Where(environment => ids.Contains(environment.Id)).ToListAsync(ct);

        return items.ToDictionary(item => item.Id, item => Map(item)!);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetVersionTagsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default) =>
        await context.EnvironmentVersions.AsNoTracking()
            .Where(version => versionIds.Contains(version.Id))
            .Select(version => new { version.Id, version.VersionTag })
            .ToDictionaryAsync(version => version.Id, version => version.VersionTag, ct);

    public async Task<ILookup<Guid, EnvironmentVersionDto>> GetVersionsForEnvironmentsAsync(
        IReadOnlyList<Guid> environmentIds,
        CancellationToken ct = default)
    {
        if (environmentIds is null or [])
            return Array.Empty<(Guid, EnvironmentVersionDto)>().ToLookup(pair => pair.Item1, pair => pair.Item2);

        var environments = await context.Environments.AsNoTracking()
            .Include(environment => environment.Versions)
            .Where(environment => environmentIds.Contains(environment.Id))
            .ToListAsync(ct);

        var audit = await VersionAudits.ForAsync(context, environments.SelectMany(environment => environment.Versions), ct);

        // Which version is in force is a domain property rather than "the newest published one", so it
        // is read off the aggregate and carried on the DTO — a resolver reimplementing the rule would
        // be a second answer that could disagree.
        return environments
            .SelectMany(environment => environment.Versions.OrderByDescending(version => version.Sequence).Select(version => (
                environment.Id,
                Version: MapVersion(version, isEffective: environment.EffectiveVersion?.Id == version.Id) with
                {
                    Audit = audit(version)
                })))
            .ToLookup(pair => pair.Id, pair => pair.Version);
    }

    // No Include of Versions: they are a batched field on the schema's Environment type.
    private IQueryable<DeliveryEnvironment> Detailed() =>
        context.Environments.AsNoTracking()
            .Include(environment => environment.CreatedBy)
            .Include(environment => environment.LastModifiedBy);

    private static EnvironmentVersionDto MapVersion(EnvironmentVersion version, bool isEffective) => new(
        version.Id,
        version.OwnerEntityId,
        version.VersionTag,
        version.Status,
        version.BlueprintVersionRef.Id,
        [.. version.Targets.OrderBy(target => target.Key.ToString(), StringComparer.Ordinal).Select(EnvironmentTargetModel.From)],
        [.. version.RequiredCapabilities],
        version.AllowsCrossTargetSlots,
        [.. version.Slots.Select(MapSlot)],
        [.. version.DeclaredOutputs.Select(output => new EnvironmentOutputDto(output.Name, output.Json, output.Sensitive))],
        [.. version.InputValues.Select(InputValueProjection.Map)],
        version.ContentHash,
        version.IsResolvable,
        version.Description,
        isEffective,
        [.. version.Slots.Select(slot => new SlotTargetsModel(
            slot.Name, [.. version.EffectiveTargetsFor(slot).Select(EnvironmentTargetModel.From)]))]);

    private static SlotDefinitionDto MapSlot(SlotDefinition slot) => new(
        slot.Name,
        [.. slot.Dimensions.Select(dimension => new SlotDimensionDto(dimension.Key, dimension.Value))],
        [.. slot.OutputOverrides.Select(output => new EnvironmentOutputDto(output.Name, output.Json, output.Sensitive))],
        [.. slot.Targets.Select(TargetEntryDto.From)],
        [.. slot.InputValues.Select(InputValueProjection.Map)],
        slot.DependsOn);

    private static EnvironmentModel? Map(DeliveryEnvironment? environment) =>
        environment is null ? null : new EnvironmentModel(
            environment.Id,
            environment.Name.Namespace,
            environment.Name.Name,
            environment.Name.ToString(),
            environment.Type,
            environment.Stage.Value,
            environment.Stage.Order,
            environment.Status,
            environment.OwnerId,
            environment.Description,
            environment.ArchiveReason,
            environment.ArchivedAt,
            ReadStoreMapping.ToAudit(environment),
            environment.ReleasesFrozenAt,
            environment.ReleasesFrozenByUserId,
            environment.ReleaseFreezeReason);
}
