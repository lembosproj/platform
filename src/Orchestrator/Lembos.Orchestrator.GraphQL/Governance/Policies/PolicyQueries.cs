using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Governance.Policies;

[QueryType]
public static partial class PolicyQueries
{
    [Operation<GetPolicyByIdQuery>]
    public static async Task<PolicyModel?> GetPolicyAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetPolicyByIdQuery, PolicyModel?>(
            new GetPolicyByIdQuery(id), cancellationToken);

    /// <summary>One policy by its qualified name, <c>namespace/name</c>.</summary>
    [Operation<GetPolicyByNameQuery>]
    public static async Task<PolicyModel?> GetPolicyByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetPolicyByNameQuery, PolicyModel?>(
            new GetPolicyByNameQuery(name), cancellationToken);

    [Operation<ListPoliciesQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<PolicyModel>> GetPoliciesAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListPoliciesFilter), nameof(ListPoliciesFilter.Status))] string? status = null,
        [AcceptedValues(typeof(ListPoliciesFilter), nameof(ListPoliciesFilter.Category))] string? category = null,
        [AcceptedValues(typeof(ListPoliciesFilter), nameof(ListPoliciesFilter.EvaluationPhase))] string? evaluationPhase = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListPoliciesQuery, Page<PolicyModel>>(
            new ListPoliciesQuery(
                new ListPoliciesFilter(search, status, category, evaluationPhase, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<PolicyModel>(page);
    }

    [Operation<ListPolicyFactsQuery>]
    public static async Task<IReadOnlyList<PolicyFactDto>> GetPolicyFactsAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListPolicyFactsQuery, IReadOnlyList<PolicyFactDto>>(
            new ListPolicyFactsQuery(), cancellationToken);
}
