using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

[QueryType]
public static partial class BlueprintQueries
{
    [Operation<GetBlueprintByIdQuery>]
    public static async Task<BlueprintModel?> GetBlueprintAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBlueprintByIdQuery, BlueprintModel?>(
            new GetBlueprintByIdQuery(id), cancellationToken);

    [Operation<GetBlueprintByNameQuery>]
    public static async Task<BlueprintModel?> GetBlueprintByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBlueprintByNameQuery, BlueprintModel?>(
            new GetBlueprintByNameQuery(name), cancellationToken);

    /// <summary>The blueprint one of its versions belongs to, or null when there is no such version.</summary>
    /// <remarks>
    /// An executor needs it: a group pins a version, and fetching the artifact takes the blueprint's name and type,
    /// which a version does not copy.
    /// </remarks>
    [Operation<GetBlueprintByVersionIdQuery>]
    public static async Task<BlueprintModel?> GetBlueprintByVersionAsync(
        Guid versionId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBlueprintByVersionIdQuery, BlueprintModel?>(
            new GetBlueprintByVersionIdQuery(versionId), cancellationToken);

    [Operation<ListBlueprintsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use blueprintsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<BlueprintModel>> GetBlueprintsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        string? type = null,
        string? toolType = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListBlueprintsQuery, PagedResult<BlueprintModel>>(
            new ListBlueprintsQuery(search, status, type, toolType, page, pageSize, ownerIds),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>blueprints</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListBlueprintsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<BlueprintModel>> GetBlueprintsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        string? type = null,
        string? toolType = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListBlueprintsPageQuery, Page<BlueprintModel>>(
            new ListBlueprintsPageQuery(
                new ListBlueprintsQuery(search, status, type, toolType, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<BlueprintModel>(page);
    }

    /// <summary>
    /// The releases a standard tool's publisher lists, newest first. A version pin may name one of these.
    /// </summary>
    /// <remarks>
    /// Served here rather than fetched by the Portal, so a CLI offers the same list and one cache answers every form.
    /// </remarks>
    [Operation<ListToolReleasesQuery>]
    public static async Task<IReadOnlyList<ToolReleaseModel>> GetToolReleasesAsync(
        string tool,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListToolReleasesQuery, IReadOnlyList<ToolReleaseModel>>(
            new ListToolReleasesQuery(tool), cancellationToken);

    /// <summary>
    /// The names an input of a blueprint type may read at a level. Each name comes with what it reads and whether every
    /// instance can answer it. This is the closed vocabulary an editor offers. With a version, the version's
    /// environment contract adds the environment outputs it may read by name.
    /// </summary>
    [PortalOnly]
    [Operation<GetValueVocabularyQuery>]
    public static async Task<IReadOnlyList<VocabularyEntryDto>> GetValueVocabularyAsync(
        string blueprintType,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? level = null,
        Guid? versionId = null) =>
        await mediator.SendAsync<GetValueVocabularyQuery, IReadOnlyList<VocabularyEntryDto>>(
            new GetValueVocabularyQuery(blueprintType, level, versionId), cancellationToken);

    /// <summary>
    /// The names an environment blueprint version's target generation may read at a level, each with what it reads.
    /// A form offers exactly what the server accepts.
    /// </summary>
    [PortalOnly]
    [Operation<GetTargetGenerationVocabularyQuery>]
    public static async Task<IReadOnlyList<VocabularyEntryDto>> GetTargetGenerationVocabularyAsync(
        Guid versionId,
        string level,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetTargetGenerationVocabularyQuery, IReadOnlyList<VocabularyEntryDto>>(
            new GetTargetGenerationVocabularyQuery(versionId, level), cancellationToken);

    /// <summary>
    /// The status of an import from a draft's module (one level's, for an environment blueprint): waiting for its
    /// reading, or what the last import did. Null when no import was ever asked for.
    /// </summary>
    [PortalOnly]
    [Operation<GetSourceInterfaceQuery>]
    public static async Task<SourceInterfaceDto?> GetSourceInterfaceAsync(
        Guid versionId,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? level = null) =>
        await mediator.SendAsync<GetSourceInterfaceQuery, SourceInterfaceDto?>(
            new GetSourceInterfaceQuery(versionId, level), cancellationToken);
}
