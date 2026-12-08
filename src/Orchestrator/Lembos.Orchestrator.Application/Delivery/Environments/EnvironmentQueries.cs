using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

// ── Read models ──

/// <summary>
/// One instance-slot a version declares. Identified by <b>name</b> across versions, which is what lets
/// a realisation survive a republish.
/// </summary>
/// <param name="DependsOn">
/// The slots of its environment that it is rolled out after. With none, it goes with the first slots, because slots
/// run in parallel unless one depends on another. It is not part of the build signature, so changing it rebuilds
/// nothing.
/// </param>
/// <param name="Targets">
/// Targets that the slot names in place of the version's targets under the same key, or beside them. A target in place
/// of the home moves the slot to another account of the same provider. Allowed only when the version allows
/// cross-target slots.
/// </param>
public sealed record SlotDefinitionDto(
    string Name,
    IReadOnlyList<SlotDimensionDto>? Dimensions = null,
    IReadOnlyList<EnvironmentOutputDto>? OutputOverrides = null,
    IReadOnlyList<TargetEntryDto>? Targets = null,
    IReadOnlyList<InstanceSpecs.InputValueDto>? InputValues = null,
    IReadOnlyList<string>? DependsOn = null);

/// <summary>
/// One slot that a version declares, as a caller sends it: a <see cref="SlotDefinitionDto"/> whose values are written
/// as inputs.
/// </summary>
public sealed record SlotDefinitionInput(
    string Name,
    IReadOnlyList<SlotDimensionDto>? Dimensions = null,
    IReadOnlyList<EnvironmentOutputDto>? OutputOverrides = null,
    IReadOnlyList<TargetEntryDto>? Targets = null,
    IReadOnlyList<InputValueInput>? InputValues = null,
    IReadOnlyList<string>? DependsOn = null);

/// <summary>
/// An execution target that an environment names, as a caller writes it. It holds the target, the alias that a module
/// uses to ask for it when the module takes several targets of one provider, and the region its provider is pinned to
/// (ADR011).
/// </summary>
/// <param name="Alias">The alias in <c>aws.network</c>; none for the provider's own configuration.</param>
/// <param name="Region">
/// Only for a provider that takes one, such as AWS or GCP. Otherwise the slot's <c>region</c> dimension.
/// </param>
public sealed record TargetEntryDto(
    Guid TargetId,
    string? Alias = null,
    string? Region = null)
{
    public static TargetEntryDto From(EnvironmentTarget target) =>
        new(target.TargetRef.Id, target.Alias, target.Region);
}

/// <summary>
/// An execution target that the work in an environment reaches, under the key that a module uses to ask for it
/// (ADR011).
/// </summary>
/// <param name="Key">The key as a module's providers map writes it: <c>aws</c>, <c>aws.network</c>.</param>
/// <param name="Provider">The provider token of its type — <c>aws</c>, <c>kubernetes</c>.</param>
public sealed record EnvironmentTargetModel(
    string Key,
    ExecutionTargetType Type,
    string Provider,
    string? Alias,
    string? Region,
    Guid TargetId)
{
    public static EnvironmentTargetModel From(EnvironmentTarget target) =>
        new(target.Key.ToString(), target.Type, target.Key.Provider, target.Alias, target.Region, target.TargetRef.Id);
}

/// <summary>What the work in one slot reaches: the version's targets with the slot's own in their place.</summary>
public sealed record SlotTargetsModel(string SlotName, IReadOnlyList<EnvironmentTargetModel> Targets);

/// <summary>
/// One fact an environment publishes for whatever runs on it, read as <c>environment.outputs.{name}</c>.
/// </summary>
/// <param name="Json">
/// The value as JSON, so an output is not restricted to strings — a boolean feature flag and a list of
/// allowed regions are both ordinary things to publish.
/// </param>
/// <param name="Sensitive">
/// Whether the value must be masked where it is shown. Terraform marks its own sensitive outputs and the
/// executor carries that through, so this is the module author's judgement rather than a guess made from
/// the name. It has a default, because a declared output is written by hand and nothing marks one yet.
/// </param>
public sealed record EnvironmentOutputDto(string Name, string Json, bool Sensitive = false);

/// <param name="RequiredCapabilities">
/// What an execution target must satisfy to host this environment: all of these capabilities, not just one of them.
/// They are read <b>once</b>, when an instance is realised, and recorded on that instance as a binding. Capabilities
/// are preferred over naming targets. Adding capacity then means registering a target that advertises them, not
/// editing every environment that could use it.
/// </param>
/// <param name="InputValues">
/// What the version supplies for its blueprint's foundation. Each slot carries its own for the slot level.
/// </param>
/// <param name="BlueprintVersionId">The environment blueprint version it is built from.</param>
/// <param name="Targets">The targets the version names, home first; each slot inherits them.</param>
/// <param name="SlotTargets">
/// What the work in each slot reaches, with what the slot names in place of the version's.
/// </param>
public sealed record EnvironmentVersionDto(
    Guid Id,
    Guid EnvironmentId,
    string VersionTag,
    VersionStatus Status,
    Guid BlueprintVersionId,
    IReadOnlyList<EnvironmentTargetModel> Targets,
    IReadOnlyList<string> RequiredCapabilities,
    bool AllowsCrossTargetSlots,
    IReadOnlyList<SlotDefinitionDto> Slots,
    IReadOnlyList<EnvironmentOutputDto> DeclaredOutputs,
    IReadOnlyList<InstanceSpecs.InputValueDto> InputValues,
    string? ContentHash,
    bool IsResolvable,
    string? Description,
    bool IsEffective = false,
    IReadOnlyList<SlotTargetsModel>? SlotTargets = null)
{
    /// <summary>Who started it and when, who published it and when, and why it was deprecated or withdrawn.</summary>
    public VersionAuditDto? Audit { get; init; }
}

/// <param name="Stage">The stage's canonical name — <c>dev</c>, <c>test</c>, <c>staging</c>, <c>prod</c>.</param>
/// <param name="StageOrder">
/// Where the stage sits in promotion order, lowest first. It is sent so that a reader sorts by it, and does not keep
/// its own ranking of stage names (ADR005).
/// </param>
public sealed record EnvironmentModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    EnvironmentType Type,
    string Stage,
    int StageOrder,
    EnvironmentStatus Status,
    Guid OwnerId,
    string? Description,
    string? ArchiveReason,
    DateTimeOffset? ArchivedAt,
    AuditDto Audit,
    DateTimeOffset? ReleasesFrozenAt = null,
    Guid? ReleasesFrozenByUserId = null,
    string? ReleaseFreezeReason = null);

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IEnvironmentReadStore
{
    Task<EnvironmentModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<EnvironmentModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);

    Task<PagedResult<EnvironmentModel>> ListAsync(
        ListEnvironmentsQuery query,
        CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<EnvironmentModel>> ListPageAsync(
        ListEnvironmentsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field that resolves an environment per parent costs one query and not N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, EnvironmentModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>
    /// The tags of these versions, whatever environment holds them. A placement's pin is named by its tag. Batched, so
    /// a field per row costs one query.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> GetVersionTagsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default);

    /// <summary>
    /// The versions of several environments at once, keyed by parent id, each environment's newest first. It is the
    /// batch behind the versions field on the schema, so a page never loads them one parent at a time.
    /// </summary>
    Task<ILookup<Guid, EnvironmentVersionDto>> GetVersionsForEnvironmentsAsync(
        IReadOnlyList<Guid> environmentIds,
        CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record GetEnvironmentByIdQuery(Guid Id)
    : IQuery<GetEnvironmentByIdQuery, EnvironmentModel?>;

internal sealed class GetEnvironmentByIdQueryHandler(IEnvironmentReadStore store)
    : IRequestHandler<GetEnvironmentByIdQuery, ValueTask<EnvironmentModel?>>
{
    public async ValueTask<EnvironmentModel?> Handle(
        GetEnvironmentByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record GetEnvironmentByNameQuery(string Name)
    : IQuery<GetEnvironmentByNameQuery, EnvironmentModel?>;

internal sealed class GetEnvironmentByNameQueryHandler(IEnvironmentReadStore store)
    : IRequestHandler<GetEnvironmentByNameQuery, ValueTask<EnvironmentModel?>>
{
    public async ValueTask<EnvironmentModel?> Handle(
        GetEnvironmentByNameQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record ListEnvironmentsQuery(
    string? Search = null,
    string? Status = null,
    string? Type = null,
    string? Stage = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListEnvironmentsQuery, PagedResult<EnvironmentModel>>;

internal sealed class ListEnvironmentsQueryHandler(IEnvironmentReadStore store)
    : IRequestHandler<ListEnvironmentsQuery, ValueTask<PagedResult<EnvironmentModel>>>
{
    public async ValueTask<PagedResult<EnvironmentModel>> Handle(
        ListEnvironmentsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListEnvironmentsQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record ListEnvironmentsPageQuery(ListEnvironmentsQuery Filter, PagingArguments Paging)
    : IQuery<ListEnvironmentsPageQuery, Page<EnvironmentModel>>;

internal sealed class ListEnvironmentsPageQueryHandler(IEnvironmentReadStore store)
    : IRequestHandler<ListEnvironmentsPageQuery, ValueTask<Page<EnvironmentModel>>>
{
    public async ValueTask<Page<EnvironmentModel>> Handle(
        ListEnvironmentsPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// One stage an environment can be at: its canonical name, where it sits in promotion order, and the other
/// spellings that mean it.
/// </summary>
/// <param name="Order">Promotion order, lowest first — the order default release-graph edges follow.</param>
/// <param name="Aliases">Spellings that parse to this stage, so a reader can show what an author may type.</param>
public sealed record EnvironmentStageModel(
    string Value,
    int Order,
    IReadOnlyList<string> Aliases,
    bool IsProduction);

/// <summary>
/// Every stage the platform knows, in promotion order (ADR005).
/// </summary>
/// <remarks>
/// It lists every known stage, not only the stages in use. A designer who draws stage lanes needs the lane for a stage
/// that no environment is at yet. A reader who sorts environments needs the order without working it out again from
/// names.
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record ListEnvironmentStagesQuery
    : IQuery<ListEnvironmentStagesQuery, IReadOnlyList<EnvironmentStageModel>>;

internal sealed class ListEnvironmentStagesQueryHandler
    : IRequestHandler<ListEnvironmentStagesQuery, ValueTask<IReadOnlyList<EnvironmentStageModel>>>
{
    public ValueTask<IReadOnlyList<EnvironmentStageModel>> Handle(
        ListEnvironmentStagesQuery request,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<EnvironmentStageModel>>(
        [
            .. EnvironmentStage.GetAll()
                .OrderBy(stage => stage.Order)
                .Select(stage => new EnvironmentStageModel(
                    stage.Value, stage.Order, [.. stage.Aliases], stage.IsProduction))
        ]);
}
