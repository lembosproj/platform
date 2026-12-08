using GreenDonut.Data;
using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;

internal sealed class BlueprintReadStore(OrchestratorDbContext context) : IBlueprintReadStore
{
    public async Task<IReadOnlyDictionary<Guid, int>> CountSubjectsUsingAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default)
    {
        if (versionIds is null or [])
            return new Dictionary<Guid, int>();

        // Narrowed in SQL to what names these versions at all; which version is in force is each aggregate's to say.
        var refs = versionIds.Select(id => EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, id)).ToList();

        var specs = await context.InstanceSpecs.AsNoTracking()
            .Include(spec => spec.Versions)
            .Where(spec => spec.Versions.Any(version => refs.Contains(version.BlueprintVersionRef)))
            .ToListAsync(ct);
        var environments = await context.Environments.AsNoTracking()
            .Include(environment => environment.Versions)
            .Where(environment => environment.Versions.Any(version => refs.Contains(version.BlueprintVersionRef)))
            .ToListAsync(ct);

        return specs
            .Select(spec => spec.EffectiveVersion?.BlueprintVersionRef.Id)
            .Concat(environments.Select(environment => environment.EffectiveVersion?.BlueprintVersionRef.Id))
            .OfType<Guid>()
            .Where(versionIds.Contains)
            .GroupBy(id => id)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    public async Task<BlueprintModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(blueprint => blueprint.Id == id, ct));

    public async Task<BlueprintModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            blueprint => blueprint.Name.Namespace == name.Namespace && blueprint.Name.Name == name.Name, ct));

    /// <remarks>
    /// Two reads rather than a join: the version table is keyed by <c>OwnerEntityId</c>, so this is two index seeks
    /// instead of a scan over every blueprint's versions.
    /// </remarks>
    public async Task<BlueprintModel?> GetByVersionIdAsync(Guid versionId, CancellationToken ct = default)
    {
        var blueprintId = await context.BlueprintVersions.AsNoTracking()
            .Where(version => version.Id == versionId)
            .Select(version => version.OwnerEntityId)
            .FirstOrDefaultAsync(ct);

        return blueprintId == Guid.Empty ? null : await GetByIdAsync(blueprintId, ct);
    }

    public async Task<PagedResult<BlueprintModel>> ListAsync(
        ListBlueprintsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var rows = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<BlueprintModel>([.. rows.Select(blueprint => Map(blueprint)!)], page, pageSize, total);
    }

    public async Task<Page<BlueprintModel>> ListPageAsync(
        ListBlueprintsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, blueprint => Map(blueprint));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Blueprint> Listed(ListBlueprintsQuery query)
    {
        var source = context.Blueprints.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(blueprint =>
                blueprint.Name.Name.Contains(term) ||
                blueprint.Name.Namespace.Contains(term) ||
                (blueprint.Description != null && blueprint.Description.Contains(term)));
        }

        if (Enum.TryParse<BlueprintStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(blueprint => blueprint.Status == status);
        if (Enum.TryParse<BlueprintType>(query.Type, ignoreCase: true, out var type))
            source = source.Where(blueprint => blueprint.Type == type);
        if (Enum.TryParse<BlueprintToolType>(query.ToolType, ignoreCase: true, out var tool))
            source = source.Where(blueprint => blueprint.ToolType == tool);
        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(blueprint => owners.Contains(blueprint.OwnerId));

        return source
            .Include(blueprint => blueprint.CreatedBy)
            .Include(blueprint => blueprint.LastModifiedBy)
            .OrderBy(blueprint => blueprint.Name.Namespace)
            .ThenBy(blueprint => blueprint.Name.Name)
            .ThenBy(blueprint => blueprint.Id);
    }

    public async Task<IReadOnlyDictionary<Guid, BlueprintModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var blueprints = await Detailed().Where(blueprint => ids.Contains(blueprint.Id)).ToListAsync(ct);
        return blueprints.ToDictionary(blueprint => blueprint.Id, blueprint => Map(blueprint)!);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetVersionTagsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default) =>
        await context.BlueprintVersions.AsNoTracking()
            .Where(version => versionIds.Contains(version.Id))
            .Select(version => new { version.Id, version.VersionTag })
            .ToDictionaryAsync(version => version.Id, version => version.VersionTag, ct);

    /// <summary>
    /// One version by its own id. <c>IsLatestRunnable</c> is always false, because the aggregate decides it and this
    /// query does not load the aggregate. Callers here want the version's content only.
    /// </summary>
    public async Task<BlueprintVersionDto?> GetVersionByIdAsync(Guid versionId, CancellationToken ct = default)
    {
        var version = await context.BlueprintVersions.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == versionId, ct);

        if (version is null)
            return null;

        var audit = await VersionAudits.ForAsync(context, [version], ct);
        return MapVersion(version, isLatestRunnable: false) with { Audit = audit(version) };
    }

    public async Task<ILookup<Guid, BlueprintVersionDto>> GetVersionsForBlueprintsAsync(
        IReadOnlyList<Guid> blueprintIds,
        CancellationToken ct = default)
    {
        var blueprints = await context.Blueprints.AsNoTracking()
            .Include(blueprint => blueprint.Versions)
            .Where(blueprint => blueprintIds.Contains(blueprint.Id))
            .ToListAsync(ct);

        var audit = await VersionAudits.ForAsync(context, blueprints.SelectMany(blueprint => blueprint.Versions), ct);

        return blueprints
            .SelectMany(blueprint => blueprint.Versions
                .OrderBy(version => version.VersionTag, StringComparer.Ordinal)
                .Select(version => (
                blueprint.Id,
                Version: version,
                // Which version is runnable-and-latest is the aggregate's decision, not a comparison anyone
                // else gets to reimplement. It rides along on the Dto so the schema's
                // latestRunnableVersionTag shares this one query rather than asking a second time.
                IsLatestRunnable: version.Id == blueprint.LatestRunnable?.Id)))
            .ToLookup(row => row.Id, row => MapVersion(row.Version, row.IsLatestRunnable) with { Audit = audit(row.Version) });
    }

    // No Include of Versions: versions are a batched field on the schema's Blueprint type.
    private IQueryable<Blueprint> Detailed() =>
        context.Blueprints.AsNoTracking()
            .Include(blueprint => blueprint.CreatedBy)
            .Include(blueprint => blueprint.LastModifiedBy);

    private static BlueprintModel? Map(Blueprint? blueprint) =>
        blueprint is null ? null : new BlueprintModel(
            blueprint.Id,
            blueprint.Name.Namespace,
            blueprint.Name.Name,
            blueprint.Name.ToString(),
            blueprint.Type,
            blueprint.ToolType,
            blueprint.Status,
            blueprint.OwnerId,
            blueprint.Description,
            blueprint.DeprecationReason,
            blueprint.ArchiveReason,
            ReadStoreMapping.ToAudit(blueprint));

    private static BlueprintVersionDto MapVersion(BlueprintVersion version, bool isLatestRunnable = false)
    {
        var tool = MapTool(version.Tool);
        var candidate = version.CandidateSource is { } source
            ? new BlueprintCandidateSourceDto(
                version.CandidateLevel?.ToString(),
                MapSource(source),
                version.CandidateRequestedAt,
                version.CandidateStatus,
                version.CandidateMessage,
                version.CandidateCheckedAt)
            : null;

        return version switch
        {
            EnvironmentBlueprintVersion environment => new EnvironmentBlueprintVersionDto(
                version.Id, version.VersionTag, version.Status, tool, version.AvailabilityStatus,
                version.AvailabilityCheckedAt, version.AvailabilityMessage, version.ResolvedDigest, version.IsRunnable,
                version.HasDigestMismatch, version.Description, isLatestRunnable, version.CheckRequestedAt,
                candidate,
                environment.SlotTool is { } slot ? MapTool(slot) : null,
                [.. environment.GeneratesTargets.Select(BlueprintCompositions.ToDto)],
                [.. environment.OutputFallbacks
                    .OrderBy(fallback => fallback.Name, StringComparer.Ordinal)
                    .Select(fallback => new OutputFallbackDto(fallback.Name, fallback.Written))],
                [.. environment.Dimensions.Select(dimension => new DimensionDefinitionDto(dimension.Name, dimension.Description))],
                version.OwnArtifactAvailability is { } ownFound ? new ArtifactFoundDto(ownFound, version.OwnArtifactMessage) : null,
                version.SlotArtifactAvailability is { } slotFound ? new ArtifactFoundDto(slotFound, version.SlotArtifactMessage) : null),
            ComponentBlueprintVersion component => new ComponentBlueprintVersionDto(
                version.Id, version.VersionTag, version.Status, tool, version.AvailabilityStatus,
                version.AvailabilityCheckedAt, version.AvailabilityMessage, version.ResolvedDigest, version.IsRunnable,
                version.HasDigestMismatch, version.Description, isLatestRunnable, version.CheckRequestedAt,
                candidate, [.. component.RunsOn]),
            ResourceBlueprintVersion resource => new ResourceBlueprintVersionDto(
                version.Id, version.VersionTag, version.Status, tool, version.AvailabilityStatus,
                version.AvailabilityCheckedAt, version.AvailabilityMessage, version.ResolvedDigest, version.IsRunnable,
                version.HasDigestMismatch, version.Description, isLatestRunnable, version.CheckRequestedAt,
                candidate, [.. resource.RunsOn]),
            _ => throw new InvalidOperationException($"No read model for {Article.Before(version.GetType().Name)}.")
        };
    }

    private static BlueprintArtifactSourceModel MapSource(BlueprintArtifactSource source) =>
        BlueprintArtifactSourceMapping.ToModel(source);

    private static BlueprintToolModel MapTool(BlueprintTool tool) => tool switch
    {
        TerraformTool terraform => new TerraformToolModel(
            MapOptionalSource(terraform.Source), terraform.Version, MapReading(terraform.Providers),
            TerraformStateModel.From(terraform.State), terraform.RunsUnder?.ToString(), DriftIgnoresOf(terraform),
            [.. terraform.Inputs.Select(ContractProjection.Input)], [.. terraform.Outputs.Select(ContractProjection.Output)]),
        OpenTofuTool openTofu => new OpenTofuToolModel(
            MapOptionalSource(openTofu.Source), openTofu.Version, MapReading(openTofu.Providers),
            TerraformStateModel.From(openTofu.State), openTofu.RunsUnder?.ToString(), DriftIgnoresOf(openTofu),
            [.. openTofu.Inputs.Select(ContractProjection.Input)], [.. openTofu.Outputs.Select(ContractProjection.Output)]),
        HelmTool helm => new HelmToolModel(
            MapOptionalSource(helm.Source), helm.Version,
            [.. helm.DriftIgnores.Select(ignore => new ObjectDriftIgnoreModel(ignore.Kind, ignore.Name, ignore.Paths))],
            [.. helm.Inputs.Select(ContractProjection.Input)], [.. helm.Outputs.Select(ContractProjection.Output)]),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(tool.Type)} tool.")
    };

    private static IReadOnlyList<ResourceDriftIgnoreModel> DriftIgnoresOf(ModuleTool module) =>
        [.. module.DriftIgnores.Select(ignore => new ResourceDriftIgnoreModel(ignore.Type, ignore.Address, ignore.Attributes))];

    private static BlueprintArtifactSourceModel? MapOptionalSource(BlueprintArtifactSource? source) =>
        source is null ? null : MapSource(source);

    private static ProviderReadingModel? MapReading(ProviderReading? reading) => reading switch
    {
        null => null,
        ProvidersRead read => new ProvidersReadModel(read.ReadFrom, read.Digest, [.. read.Requirements.Select(MapRequirement)]),
        ProvidersUnreadable unreadable => new ProvidersUnreadableModel(unreadable.ReadFrom, unreadable.Digest, unreadable.Reason),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(reading.Type)} reading.")
    };

    private static ProviderRequirementModel MapRequirement(ProviderRequirement requirement) => requirement switch
    {
        TargetedProviderRequirement targeted => new TargetedProviderRequirementModel(
            targeted.LocalName, targeted.Source, targeted.Alias, targeted.TargetType, targeted.Key.ToString()),
        CredentiallessProviderRequirement => new CredentiallessProviderRequirementModel(
            requirement.LocalName, requirement.Source, requirement.Alias),
        ModuleConfiguredProviderRequirement => new ModuleConfiguredProviderRequirementModel(
            requirement.LocalName, requirement.Source, requirement.Alias),
        UnsupportedProviderRequirement => new UnsupportedProviderRequirementModel(
            requirement.LocalName, requirement.Source, requirement.Alias),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(requirement.Type)} requirement.")
    };

}
