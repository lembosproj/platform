using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

// ── Read models ──

/// <summary>
/// One value that a spec version supplies for a blueprint parameter: the property it fills, and how it is written.
/// </summary>
/// <param name="Name">
/// The schema property this fills, or a dotted path within one. For example, <c>ingress.host</c> fills a member of an
/// object-typed parameter without restating the rest of it.
/// </param>
public sealed record InputValueDto(string Name, ValueExpressionModel Expression);

/// <summary>
/// Where a secret lives, never the secret itself. The module is handed a reference that it mounts (ADR014).
/// </summary>
/// <param name="VaultPath">
/// The path in the vault. It may interpolate the vocabulary, for example <c>secret/{{ environment.name }}/db</c>.
/// </param>
/// <param name="Key">The key within it.</param>
/// <param name="Version">
/// The vault's version to read. Without one, the current version is read, so a rotation needs no release.
/// </param>
public sealed record SecretReferenceDto(string VaultPath, string Key, string? Version = null);

/// <summary>
/// One environment a version wants, as input: the entries a caller sends when publishing.
/// </summary>
/// <param name="SlotNames">
/// The slots it occupies there, one instance each. The names are always concrete. "One slot", "every slot" and "every
/// production environment" are conveniences of the caller, resolved to names before they are sent. So a published
/// version cannot come to mean more as more environments and slots are added.
/// </param>
/// <param name="InputOverrides">
/// Values that replace the version's own in this environment: a value for one component in one environment.
/// </param>
/// <param name="SlotOverrides">
/// Values that one slot of it reads over the environment's values: the nearest layer.
/// </param>
/// <param name="SlotRounds">
/// The order a release deploys to the slots, as rounds of slots deployed together. Null for the environment's order.
/// </param>
public sealed record PlacementIntentEntryInput(
    Guid EnvironmentId,
    IReadOnlyList<string> SlotNames,
    IReadOnlyList<InputValueInput>? InputOverrides = null,
    IReadOnlyList<SlotValuesInput>? SlotOverrides = null,
    IReadOnlyList<IReadOnlyList<string>>? SlotRounds = null);

/// <summary>What one slot reads instead of its environment's values.</summary>
public sealed record SlotValuesInput(string SlotName, IReadOnlyList<InputValueInput> InputValues);

/// <summary>One environment a draft asks to run in, and the slots it occupies there, one instance each.</summary>
/// <param name="SlotRounds">
/// The order a release deploys to them, as rounds. Each round holds the slots deployed together, and the rounds run in
/// sequence. Null for the environment's own order. A slot that no round names goes into a last round of its own.
/// </param>
public sealed record SpecPlacementInput(
    Guid EnvironmentId,
    IReadOnlyList<string> SlotNames,
    IReadOnlyList<IReadOnlyList<string>>? SlotRounds = null);

/// <summary>What one environment a draft is placed in supplies instead of the version's own values.</summary>
/// <param name="Rules">How each input it sets lies over Common. An input with no rule reads as it always has.</param>
public sealed record EnvironmentInputOverridesInput(
    Guid EnvironmentId,
    IReadOnlyList<InputValueInput> InputValues,
    IReadOnlyList<InputMergeRuleInput>? Rules = null);

/// <summary>What one slot a draft runs in supplies over its environment's values.</summary>
/// <param name="Rules">How each input it sets lies over its environment's layer.</param>
public sealed record SlotInputOverridesInput(
    Guid EnvironmentId,
    string SlotName,
    IReadOnlyList<InputValueInput> InputValues,
    IReadOnlyList<InputMergeRuleInput>? Rules = null);

/// <summary>How a layer's value for one input lies over the layers above it.</summary>
/// <param name="Key">For a list of objects merged, the member an item is matched on.</param>
public sealed record InputMergeRuleInput(string InputName, [property: AcceptedValues(typeof(InputMergeMode))] string Mode, string? Key = null);

public sealed record RetentionPolicyInput(
    bool DeletionProtected,
    TimeSpan? OrphanGrace = null,
    bool SnapshotBeforeDecommission = false);

/// <summary>One environment a release enters, under the key the path's edges name it by.</summary>
public sealed record ReleaseNodeInput(string Key, Guid EnvironmentId);

/// <param name="FromKey">Null for an entry point — where a release enters the graph.</param>
public sealed record ReleaseEdgeInput(string ToKey, string? FromKey = null);

public sealed record ReleaseGraphInput(
    IReadOnlyList<ReleaseNodeInput> Nodes,
    IReadOnlyList<ReleaseEdgeInput> Edges);

public sealed record ReleaseNodeDto(string Key, Guid EnvironmentId);

public sealed record ReleaseEdgeDto(string? FromKey, string ToKey);

public sealed record ReleaseGraphDto(
    IReadOnlyList<ReleaseNodeDto> Nodes,
    IReadOnlyList<ReleaseEdgeDto> Edges);

/// <summary>One environment a version wants, and exactly which of its slots.</summary>
/// <param name="SlotOverrides">
/// Each slot with a layer of its own, and what it reads over the environment's values.
/// </param>
/// <param name="HasEnvironmentLayer">
/// Whether the environment has a layer of its own, whether or not anything is written in it yet.
/// </param>
/// <param name="SlotRounds">
/// The order a release deploys to the slots, as rounds of slots deployed together. Null when the version follows the
/// environment's order.
/// </param>
public sealed record PlacementIntentEntryDto(
    Guid EnvironmentId,
    IReadOnlyList<string> SlotNames,
    IReadOnlyList<InputValueDto> InputOverrides,
    IReadOnlyList<SlotValuesDto>? SlotOverrides = null,
    bool HasEnvironmentLayer = false,
    IReadOnlyList<InputMergeRuleDto>? InputRules = null,
    IReadOnlyList<IReadOnlyList<string>>? SlotRounds = null);

/// <param name="Rules">How each input the slot sets lies over its environment's layer.</param>
public sealed record SlotValuesDto(
    string SlotName,
    IReadOnlyList<InputValueDto> InputValues,
    IReadOnlyList<InputMergeRuleDto>? Rules = null);

/// <summary>How a layer's value for one input lies over the layers above it.</summary>
public sealed record InputMergeRuleDto(string InputName, [property: AcceptedValues(typeof(InputMergeMode))] string Mode, string? Key);

/// <summary>What may be done to a resource's instance once intent stops naming it.</summary>
public sealed record RetentionPolicyDto(
    bool DeletionProtected,
    TimeSpan? OrphanGrace,
    bool SnapshotBeforeDecommission);

/// <param name="BlueprintVersionId">
/// The blueprint version this version runs everywhere it lands, and the schema its values are checked against.
/// </param>
/// <param name="ReleaseGraph">The path the version declares, as written — what its editor reads.</param>
/// <param name="ReleasePath">
/// The path its release walks. It is the path the version declares. Without one, it is the path that the version's
/// intent implies: its environments, one stage at a time (ADR015). Null when the version names no environment.
/// </param>
public sealed record InstanceSpecVersionDto(
    Guid Id,
    Guid InstanceSpecId,
    string VersionTag,
    VersionStatus Status,
    Guid BlueprintVersionId,
    IReadOnlyList<InputValueDto> InputValues,
    string? ContentHash,
    bool IsResolvable,
    string? Description,
    bool IsEffective = false,
    IReadOnlyList<PlacementIntentEntryDto>? Intent = null,
    RetentionPolicyDto? Retention = null,
    ReleaseGraphDto? ReleaseGraph = null,
    ReleaseGraphDto? ReleasePath = null)
{
    /// <summary>Who started it and when, who published it and when, and why it was deprecated or withdrawn.</summary>
    public VersionAuditDto? Audit { get; init; }
}

/// <param name="ComponentId">
/// The subject the spec is for: a component's id, or a resource's id for a resource spec. It is named for the case
/// that came first. <paramref name="Type"/> says which it is.
/// </param>
/// <param name="Type">An <c>InstanceSpecType</c>: <c>Component</c> or <c>Resource</c>.</param>
/// <param name="ReleasesSuspendedAt">
/// When the subject's releases were suspended. Null while they may proceed (ADR015).
/// </param>
/// <param name="SuspendedEnvironmentIds">
/// The environments the suspension covers. When it names no environments and no stages, it covers every environment.
/// </param>
/// <param name="SuspendedStages">
/// The stages the suspension covers. When it names no stages and no environments, it covers every stage.
/// </param>
public sealed record InstanceSpecModel(
    Guid Id,
    Guid ComponentId,
    Guid OwnerId,
    AuditDto Audit,
    InstanceSpecType Type = default,
    DateTimeOffset? ReleasesSuspendedAt = null,
    Guid? ReleasesSuspendedByUserId = null,
    string? ReleaseSuspensionReason = null,
    IReadOnlyList<Guid>? SuspendedEnvironmentIds = null,
    IReadOnlyList<string>? SuspendedStages = null);

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IInstanceSpecReadStore
{
    Task<InstanceSpecModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<InstanceSpecModel?> GetForComponentAsync(Guid componentId, CancellationToken ct = default);

    Task<InstanceSpecModel?> GetForResourceAsync(Guid resourceId, CancellationToken ct = default);

    /// <summary>
    /// Batched by-id lookup, so a field resolving a component spec per parent costs one query rather than N.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, InstanceSpecModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>
    /// The versions of several component specs at once, keyed by spec id. This is the batch behind the versions field
    /// on the schema, so a page never loads them one spec at a time.
    /// </summary>
    Task<ILookup<Guid, InstanceSpecVersionDto>> GetVersionsForInstanceSpecsAsync(
        IReadOnlyList<Guid> specIds,
        CancellationToken ct = default);

    /// <summary>
    /// Versions by their own ids, whichever spec holds them. This is for things that name a version but not its spec,
    /// such as a deploy that records which version it realised.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, InstanceSpecVersionDto>> GetVersionsByIdsAsync(
        IReadOnlyList<Guid> versionIds,
        CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetInstanceSpecByIdQuery(Guid Id)
    : IQuery<GetInstanceSpecByIdQuery, InstanceSpecModel?>;

internal sealed class GetInstanceSpecByIdQueryHandler(IInstanceSpecReadStore store)
    : IRequestHandler<GetInstanceSpecByIdQuery, ValueTask<InstanceSpecModel?>>
{
    public async ValueTask<InstanceSpecModel?> Handle(
        GetInstanceSpecByIdQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetInstanceSpecForComponentQuery(Guid ComponentId)
    : IQuery<GetInstanceSpecForComponentQuery, InstanceSpecModel?>;

internal sealed class GetInstanceSpecForComponentQueryHandler(IInstanceSpecReadStore store)
    : IRequestHandler<GetInstanceSpecForComponentQuery, ValueTask<InstanceSpecModel?>>
{
    public async ValueTask<InstanceSpecModel?> Handle(
        GetInstanceSpecForComponentQuery request,
        CancellationToken cancellationToken) =>
        await store.GetForComponentAsync(request.ComponentId, cancellationToken);
}

/// <summary>
/// The spec describing how one resource is provisioned: where, from which blueprint, and in what order.
/// </summary>
[RequiresPermission(PermissionNames.CatalogResourcesRead)]
public sealed record GetInstanceSpecForResourceQuery(Guid ResourceId)
    : IQuery<GetInstanceSpecForResourceQuery, InstanceSpecModel?>;

internal sealed class GetInstanceSpecForResourceQueryHandler(IInstanceSpecReadStore store)
    : IRequestHandler<GetInstanceSpecForResourceQuery, ValueTask<InstanceSpecModel?>>
{
    public async ValueTask<InstanceSpecModel?> Handle(
        GetInstanceSpecForResourceQuery request,
        CancellationToken cancellationToken) =>
        await store.GetForResourceAsync(request.ResourceId, cancellationToken);
}

/// <summary>
/// What a spec version may read from: the entries this component declares a dependency on, each with
/// the outputs its blueprint actually publishes.
/// </summary>
/// <remarks>
/// <b>What lets the editor offer instead of asking.</b> A reference to an output that was never in the contract
/// should not be typeable in the first place. That removes misspellings as a whole class of failure, rather than
/// catching each one at publish and explaining it.
/// <para>
/// It is limited to declared dependencies because publishing refuses anything else. A spec that reads an entry the
/// catalogue has no dependency for is an edge the relations map cannot draw. A picker that offered targets the
/// server would refuse would produce invalid specs.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record ListComponentDependencyOutputsQuery(Guid ComponentId)
    : IQuery<ListComponentDependencyOutputsQuery, IReadOnlyList<DependencyTargetDto>>;

/// <summary>
/// One entry a component may read from, and what it publishes.
/// </summary>
/// <param name="OutputKeys">
/// The keys the target blueprint's runnable version declares. Empty means that its blueprint promises nothing in
/// particular. That is not the same as promising nothing, so the editor should let an author name a key rather than
/// refuse the target.
/// </param>
/// <param name="Outputs">
/// The same outputs with the type each declares, so an editor offers only those that fit a value.
/// </param>
public sealed record DependencyTargetDto(
    string TargetType,
    Guid TargetId,
    string QualifiedName,
    IReadOnlyList<string> OutputKeys,
    IReadOnlyList<DependencyOutputDto>? Outputs = null);

/// <param name="TypeSchema">The output's JSON Schema. Null when it declares none, and then it fits anything.</param>
public sealed record DependencyOutputDto(string Name, string? TypeSchema);

internal sealed class ListComponentDependencyOutputsQueryHandler(
    Domain.Aggregates.Catalog.Components.IComponentReader components,
    Domain.Aggregates.Catalog.Resources.IResourceReader resources,
    IBlueprintReader blueprints)
    : IRequestHandler<ListComponentDependencyOutputsQuery, ValueTask<IReadOnlyList<DependencyTargetDto>>>
{
    public async ValueTask<IReadOnlyList<DependencyTargetDto>> Handle(
        ListComponentDependencyOutputsQuery request,
        CancellationToken cancellationToken)
    {
        if (await components.GetAsync(request.ComponentId, cancellationToken) is not { } component)
            return [];

        var targets = new List<DependencyTargetDto>();

        foreach (var dependency in component.DependsOn)
        {
            var target = dependency.Target;

            var (name, blueprintId) = target.Type switch
            {
                CatalogEntityTypes.Component when
                    await components.GetAsync(target.Id, cancellationToken) is { } dependent =>
                    (dependent.Name.ToString(), (Guid?)dependent.BlueprintId),
                CatalogEntityTypes.Resource when
                    await resources.GetAsync(target.Id, cancellationToken) is { } resource =>
                    (resource.Name.ToString(), (Guid?)resource.BlueprintId),
                _ => (null, null)
            };

            // A declared edge whose target the platform cannot load is skipped rather than offered
            // with a blank name. It is either gone or unreadable, and neither is something an author
            // can write a working reference against.
            if (name is null || blueprintId is null)
                continue;

            var blueprint = await blueprints.GetAsync(blueprintId.Value, cancellationToken);

            targets.Add(new DependencyTargetDto(
                target.Type,
                target.Id,
                name,
                ReadOutputKeys(blueprint?.LatestRunnable),
                ReadOutputs(blueprint?.LatestRunnable)));
        }

        return [.. targets.OrderBy(entry => entry.QualifiedName, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The outputs a version declares, by name. Empty when there is no runnable version, or when it declares none.
    /// The caller treats empty as "let them type one" rather than as "this target has no outputs", because declaring
    /// nothing promises nothing in particular.
    /// </summary>
    private static IReadOnlyList<DependencyOutputDto> ReadOutputs(BlueprintVersion? version) =>
        version is null
            ? []
            : [.. version.EveryOutput.Select(at => at.Output).OrderBy(output => output.Name, StringComparer.Ordinal)
                .Select(output => new DependencyOutputDto(output.Name, output.TypeSchema))];

    private static IReadOnlyList<string> ReadOutputKeys(BlueprintVersion? version) =>
        version is null
            ? []
            : [.. version.EveryOutput.Select(at => at.Output.Name).Order(StringComparer.Ordinal)];
}
