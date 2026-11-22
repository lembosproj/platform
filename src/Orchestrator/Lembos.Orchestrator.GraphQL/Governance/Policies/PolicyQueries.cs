using DispatchR;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.GraphQL.Common;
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
    [UseOffsetPaging(IncludeTotalCount = true)]
    public static async Task<CollectionSegment<PolicyModel>> GetPoliciesAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        string? category = null,
        string? evaluationPhase = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListPoliciesQuery, PagedResult<PolicyModel>>(
            new ListPoliciesQuery(search, status, category, evaluationPhase, page, pageSize, OwnerIds: ownerIds),
            cancellationToken);

        return result.ToSegment();
    }

    [Operation<ListPolicyFactsQuery>]
    public static async Task<IReadOnlyList<PolicyFactDto>> GetPolicyFactsAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListPolicyFactsQuery, IReadOnlyList<PolicyFactDto>>(
            new ListPolicyFactsQuery(), cancellationToken);
}
