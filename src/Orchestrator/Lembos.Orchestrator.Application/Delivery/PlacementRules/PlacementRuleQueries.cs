using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Delivery.PlacementRules;

// ── Read models ──

/// <summary>
/// One concrete slot: a name within one environment. A slot name means nothing outside the environment
/// that declares it, so a rule never lists a bare one.
/// </summary>
public sealed record SlotRefDto(Guid EnvironmentId, string SlotName);

/// <summary>
/// Which workloads a rule covers. Every field is optional and unset means "any", so an empty selector matches
/// everything. That is how a platform-wide default is written.
/// </summary>
public sealed record WorkloadSelectorDto(
    Guid? BusinessDomainId = null,
    Guid? SoftwareSystemId = null,
    string? SubjectType = null,
    Guid? SubjectId = null,
    Guid? OwnerGroupId = null,
    string? BlueprintType = null);

/// <summary>
/// Which environments a rule covers. It selects <b>environments, never slots</b>. The topology decides which slots of
/// an admitted environment a workload occupies, and answering that here as well would give two mechanisms for one
/// thing.
/// </summary>
public sealed record EnvironmentSelectorDto(
    Guid? EnvironmentId = null,
    string? EnvironmentType = null,
    string? Stage = null);

public sealed record PlacementRuleDto(
    Guid Id,
    string Name,
    string? Description,
    PlacementRuleStatus Status,
    PlacementMode Mode,
    WorkloadSelectorDto WorkloadSelector,
    EnvironmentSelectorDto EnvironmentSelector,
    IReadOnlyList<SlotRefDto> AllowedSlots,
    int Priority,
    int Specificity,
    Guid OwnerId,
    AuditDto Audit);

/// <summary>
/// One environment a workload resolved to, and why. The governing rule is included, so that "why was this allowed
/// here" can be answered without running the resolver again against rules that may have changed since.
/// </summary>
/// <param name="IsWanted">
/// Whether the workload's effective spec version asks for this environment at all. A refused environment that nobody
/// asked for is noise. A refused environment that somebody declared is the row that the platform exists to produce.
/// </param>
/// <param name="ClampedAway">
/// How many slots the workload asked for that the governing rule's ceiling removed. Usually zero, and always shown
/// when it is not.
/// </param>
public sealed record PlacementDto(
    Guid EnvironmentId,
    string EnvironmentName,
    string Stage,
    IReadOnlyList<string> SlotNames,
    Guid? GoverningRuleId,
    string? GoverningRuleName,
    bool IsAdmitted,
    int SelectedButUnavailable,
    bool IsWanted = false,
    int ClampedAway = 0);

// ── Queries ──

[RequiresPermission(PermissionNames.DeliveryPlacementRulesRead)]
public sealed record GetPlacementRuleQuery(Guid Id) : IQuery<GetPlacementRuleQuery, PlacementRuleDto?>;

[RequiresPermission(PermissionNames.DeliveryPlacementRulesRead)]
public sealed record ListPlacementRulesQuery(
    string? Status = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null) : IQuery<ListPlacementRulesQuery, PagedResult<PlacementRuleDto>>;

/// <summary>
/// Where one workload may be placed, across every active environment.
/// </summary>
/// <remarks>
/// Environments that no rule admits come back marked, not filtered out. A shorter list answers "where can this go"
/// truthfully, but it does not answer "why not there" at all. The second is the question somebody has when the list
/// is shorter than they expected.
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryPlacementRulesRead)]
public sealed record ResolvePlacementQuery(
    string SubjectType,
    Guid SubjectId) : IQuery<ResolvePlacementQuery, IReadOnlyList<PlacementDto>>;

// ── Read store ──

public interface IPlacementRuleReadStore
{
    Task<PlacementRuleDto?> GetAsync(Guid id, CancellationToken ct = default);
    Task<PagedResult<PlacementRuleDto>> ListAsync(ListPlacementRulesQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<PlacementRuleDto>> ListPageAsync(
        ListPlacementRulesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);
}

// ── Handlers ──

internal sealed class GetPlacementRuleQueryHandler(IPlacementRuleReadStore store)
    : IRequestHandler<GetPlacementRuleQuery, ValueTask<PlacementRuleDto?>>
{
    public async ValueTask<PlacementRuleDto?> Handle(
        GetPlacementRuleQuery request,
        CancellationToken cancellationToken) =>
        await store.GetAsync(request.Id, cancellationToken);
}

internal sealed class ListPlacementRulesQueryHandler(IPlacementRuleReadStore store)
    : IRequestHandler<ListPlacementRulesQuery, ValueTask<PagedResult<PlacementRuleDto>>>
{
    public async ValueTask<PagedResult<PlacementRuleDto>> Handle(
        ListPlacementRulesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListPlacementRulesQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.DeliveryPlacementRulesRead)]
public sealed record ListPlacementRulesPageQuery(ListPlacementRulesQuery Filter, PagingArguments Paging)
    : IQuery<ListPlacementRulesPageQuery, Page<PlacementRuleDto>>;

internal sealed class ListPlacementRulesPageQueryHandler(IPlacementRuleReadStore store)
    : IRequestHandler<ListPlacementRulesPageQuery, ValueTask<Page<PlacementRuleDto>>>
{
    public async ValueTask<Page<PlacementRuleDto>> Handle(
        ListPlacementRulesPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// Answers "where may this workload go" by running <see cref="PlacementResolver"/> over every active
/// environment.
/// </summary>
/// <remarks>
/// The resolver is a pure function over data that is already resolved, so the lookups happen here. The catalog entry
/// gives the workload its system, domain, owner and blueprint type. Each environment gives the slots that its effective
/// version declares, and its realisations say which of those slots accept work now. That last split is the point of
/// the four-phase model. A slot can be declared and not yet realised, or realised and draining, and both are different
/// from "not admitted".
/// <para>
/// Environments that no rule admits come back marked, not filtered out, because a shorter list cannot answer "why not
/// there".
/// </para>
/// </remarks>
internal sealed class ResolvePlacementQueryHandler(
    IComponentReader components,
    IResourceReader resources,
    ISoftwareSystemReader systems,
    IBlueprintReader blueprints,
    IEnvironmentReader environments,
    IEnvironmentInstanceReader environmentInstances,
    IPlacementRuleReader rules,
    IInstanceSpecReader specs)
    : IRequestHandler<ResolvePlacementQuery, ValueTask<IReadOnlyList<PlacementDto>>>
{
    public async ValueTask<IReadOnlyList<PlacementDto>> Handle(
        ResolvePlacementQuery request,
        CancellationToken cancellationToken)
    {
        var workload = await PlacementContexts.BuildWorkloadAsync(
            request.SubjectType, request.SubjectId, components, resources, systems, blueprints,
            cancellationToken);

        var activeRules = await rules.GetActiveAsync(cancellationToken);

        // What the workload asks for, which is its own declaration now rather than the rule's. The
        // effective version, because that is the one anything deploying today would read — a draft
        // states an intention nobody has committed to.
        var intent = (await specs.GetBySubjectIdAsync(request.SubjectId, cancellationToken))
            ?.EffectiveVersion?.Intent;

        var candidates = new List<EnvironmentCandidate>();
        var names = new Dictionary<Guid, string>();

        foreach (var environment in await environments.GetActiveAsync(cancellationToken))
        {
            // An environment with nothing published declares no slots, so it is not an environment yet.
            var candidate = await PlacementContexts.BuildCandidateAsync(
                environment, environmentInstances, cancellationToken);

            if (candidate is null)
                continue;

            names[environment.Id] = environment.Name.ToString();
            candidates.Add(candidate);
        }

        return
        [
            .. PlacementResolver.Resolve(
                    workload,
                    candidates,
                    activeRules,
                    environment => intent?.EntryFor(environment.EnvironmentRef)?.SlotNames)
                .Select(resolution => new PlacementDto(
                    resolution.Environment.EnvironmentRef.Id,
                    names.GetValueOrDefault(resolution.Environment.EnvironmentRef.Id, string.Empty),
                    resolution.Environment.Stage.Value,
                    resolution.SlotNames,
                    resolution.GoverningRule?.Id,
                    resolution.GoverningRule?.Name.ToString(),
                    resolution.IsAdmitted,
                    resolution.SelectedButUnavailable,
                    // Wanted, and whether a ceiling took any of it away. A workload running in fewer
                    // places than it declared is a fact its author is entitled to see, together with
                    // the name of the rule that decided it.
                    // Wanted *here* — an intent that names other environments does not want this one.
                    intent?.EntryFor(resolution.Environment.EnvironmentRef) is not null,
                    resolution.ClampedAway))
        ];
    }
}
