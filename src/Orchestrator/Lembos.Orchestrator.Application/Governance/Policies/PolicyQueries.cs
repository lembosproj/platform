using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Governance.Policies;

// ── Read models ──

/// <summary>
/// What a policy covers. Empty means everything at its evaluation phase.
/// </summary>
/// <remarks>
/// Naming specific entities is this type's job, on purpose. It is the supported way to say "this policy applies only
/// to these things" without putting identities inside a condition.
/// </remarks>
public sealed record PolicyScopeDto(
    IReadOnlyList<string>? EntityTypes = null,
    IReadOnlyList<string>? SpecificEntities = null);

/// <param name="AllowedValues">
/// Every value that the fact can be supplied with, where those values are a closed set. An editor offers these values,
/// and a rule is held to them. Null where the set is open.
/// </param>
/// <param name="IsSet">
/// Whether the fact is supplied as a set, so that an editor can say "has" and not "is". A rule on a set holds where any
/// member meets it. A negated rule holds where no member meets it.
/// </param>
public sealed record PolicyFactDto(
    string Field,
    PolicyFactValueType ValueType,
    IReadOnlyList<string> SupportedOperators,
    IReadOnlyList<string>? AllowedValues = null,
    bool IsSet = false);

public sealed record PolicyVersionDto(
    Guid Id,
    Guid PolicyId,
    string VersionTag,
    VersionStatus Status,
    PolicyEnforcement Enforcement,
    PolicyEvaluationPhase EvaluationPhase,
    IReadOnlyList<PolicyRuleModel> Rules,
    IReadOnlyList<string> RuleDescriptions,
    string? ExternalEvaluatorRef,
    string? ContentHash,
    bool IsResolvable,
    string? Description,
    bool IsEffective = false,
    IReadOnlyList<PolicyRuleModel>? Conditions = null,
    PolicyApprovalRequirementDto? ApprovalRequirement = null,
    ReleaseQueueDiscipline? ReleaseQueue = null);

/// <summary>
/// How many distinct people must agree to an intent that a policy version covers, and which groups they must be members
/// of (ADR006).
/// </summary>
/// <param name="Scope">
/// <c>OwningGroupAndAbove</c> (the default, where none is given): members of the group that owns the work or of a group
/// above it. <c>OwningGroup</c>: members of the owning group only. Either way, people holding the approve permission.
/// </param>
public sealed record PolicyApprovalRequirementDto(int Approvers, string? Scope = null);

public sealed record PolicyModel(
    Guid Id,
    string Namespace,
    string Name,
    string QualifiedName,
    PolicyCategory Category,
    PolicyStatus Status,
    Guid OwnerId,
    string? Description,
    PolicyScopeDto Scope,
    AuditDto Audit);

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IPolicyReadStore
{
    Task<PolicyModel?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<PolicyModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default);

    Task<PagedResult<PolicyModel>> ListAsync(ListPoliciesQuery query, CancellationToken ct = default);

    /// <summary>The same list, a keyset page at a time (ADR009).</summary>
    Task<Page<PolicyModel>> ListPageAsync(
        ListPoliciesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>Batched by-id lookup, so a field resolving a policy per parent costs one query rather than N.</summary>
    Task<IReadOnlyDictionary<Guid, PolicyModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default);

    /// <summary>
    /// The versions of several policies at once, keyed by policy id. The aggregate decides which version is effective,
    /// and no column stores it. So the schema's <c>effectiveVersion</c> is a resolver over these versions, and a list
    /// that does not ask for it never loads a policy's history.
    /// </summary>
    Task<ILookup<Guid, PolicyVersionDto>> GetVersionsForPoliciesAsync(
        IReadOnlyList<Guid> policyIds,
        CancellationToken ct = default);
}

[RequiresPermission(PermissionNames.GovernancePoliciesRead)]
public sealed record GetPolicyByIdQuery(Guid Id) : IQuery<GetPolicyByIdQuery, PolicyModel?>;

internal sealed class GetPolicyByIdQueryHandler(IPolicyReadStore store)
    : IRequestHandler<GetPolicyByIdQuery, ValueTask<PolicyModel?>>
{
    public async ValueTask<PolicyModel?> Handle(GetPolicyByIdQuery request, CancellationToken cancellationToken) =>
        await store.GetByIdAsync(request.Id, cancellationToken);
}

[RequiresPermission(PermissionNames.GovernancePoliciesRead)]
public sealed record GetPolicyByNameQuery(string Name)
    : IQuery<GetPolicyByNameQuery, PolicyModel?>;

internal sealed class GetPolicyByNameQueryHandler(IPolicyReadStore store)
    : IRequestHandler<GetPolicyByNameQuery, ValueTask<PolicyModel?>>
{
    public async ValueTask<PolicyModel?> Handle(
        GetPolicyByNameQuery request,
        CancellationToken cancellationToken) =>
        await store.GetByNameAsync(RequestMapping.ToQualifiedName(request.Name), cancellationToken);
}

[RequiresPermission(PermissionNames.GovernancePoliciesRead)]
public sealed record ListPoliciesQuery(
    string? Search = null,
    string? Status = null,
    string? Category = null,
    string? EvaluationPhase = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    IReadOnlyList<Guid>? OwnerIds = null)
    : IQuery<ListPoliciesQuery, PagedResult<PolicyModel>>;

internal sealed class ListPoliciesQueryHandler(IPolicyReadStore store)
    : IRequestHandler<ListPoliciesQuery, ValueTask<PagedResult<PolicyModel>>>
{
    public async ValueTask<PagedResult<PolicyModel>> Handle(
        ListPoliciesQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(request, cancellationToken);
}

/// <summary>The rows of <see cref="ListPoliciesQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.GovernancePoliciesRead)]
public sealed record ListPoliciesPageQuery(ListPoliciesQuery Filter, PagingArguments Paging)
    : IQuery<ListPoliciesPageQuery, Page<PolicyModel>>;

internal sealed class ListPoliciesPageQueryHandler(IPolicyReadStore store)
    : IRequestHandler<ListPoliciesPageQuery, ValueTask<Page<PolicyModel>>>
{
    public async ValueTask<Page<PolicyModel>> Handle(
        ListPoliciesPageQuery request,
        CancellationToken cancellationToken) =>
        await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
}

/// <summary>
/// The fact vocabulary that a rule may address, with the operators each fact supports. It comes from the closed set in
/// code, not from a table. A fact exists because something supplies it.
/// </summary>
[RequiresPermission(PermissionNames.GovernancePoliciesRead)]
public sealed record ListPolicyFactsQuery
    : IQuery<ListPolicyFactsQuery, IReadOnlyList<PolicyFactDto>>;

/// <summary>
/// The fact vocabulary comes from the closed set in code, not from a table. A fact exists because
/// something supplies it, so a database row could only ever disagree with reality.
/// </summary>
internal sealed class ListPolicyFactsQueryHandler
    : IRequestHandler<ListPolicyFactsQuery, ValueTask<IReadOnlyList<PolicyFactDto>>>
{
    public ValueTask<IReadOnlyList<PolicyFactDto>> Handle(
        ListPolicyFactsQuery request,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<PolicyFactDto> facts =
        [
            .. PolicyFact.GetAll()
                .OrderBy(fact => fact.Field, StringComparer.Ordinal)
                .Select(fact => new PolicyFactDto(
                    fact.Field,
                    fact.ValueType,
                    [.. Enum.GetValues<PolicyRuleOperator>()
                        .Where(fact.Supports)
                        .Select(op => op.ToString())],
                    fact.AllowedValues,
                    fact.IsSet))
        ];

        return ValueTask.FromResult(facts);
    }
}

/// <summary>A verdict a step recorded, read as a step's report shows it.</summary>
public sealed record PolicyEvaluationDto(
    Guid PolicyId,
    Guid PolicyVersionId,
    string PolicyName,
    PolicyEvaluationPhase EvaluationPhase,
    PolicyEnforcement Enforcement,
    string RuleSummary,
    PolicyOutcome Outcome,
    string? Message,
    bool IsBlocking,
    bool RequiresApproval,
    bool Undecided,
    int RequiredApprovals = 0,
    ApproverScope? ApproverScope = null)
{
    /// <summary>
    /// A recorded verdict, with what it means. <c>IsBlocking</c> and <c>RequiresApproval</c> come from the verdict
    /// itself, so a reader never has to work them out again from the outcome and the enforcement.
    /// </summary>
    public static PolicyEvaluationDto From(PolicyEvaluation evaluation) =>
        new(evaluation.PolicyId, evaluation.PolicyVersionId, evaluation.PolicyName, evaluation.EvaluationPhase,
            evaluation.Enforcement, evaluation.RuleSummary, evaluation.Outcome, evaluation.Message, evaluation.IsBlocking,
            evaluation.RequiresApproval, evaluation.Undecided, evaluation.RequiredApprovals, evaluation.ApproverScope);
}
