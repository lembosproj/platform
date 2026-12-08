using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.ServiceAccounts;

[QueryType]
public static partial class ServiceAccountQueries
{
    /// <summary>
    /// An owned account as Identity must hold it, credential included. Only the sync reads it.
    /// </summary>
    /// <remarks>
    /// A field of its own, not more fields on <c>serviceAccount</c>, so the one read that returns a secret is one no
    /// page selects from, under a permission no person holds.
    /// </remarks>
    [Operation<GetServiceAccountForSyncQuery>]
    public static async Task<ServiceAccountSyncModel?> GetServiceAccountForSyncAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetServiceAccountForSyncQuery, ServiceAccountSyncModel?>(
            new GetServiceAccountForSyncQuery(id), cancellationToken);

    [Operation<GetServiceAccountByIdQuery>]
    public static async Task<ServiceAccountModel?> GetServiceAccountAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetServiceAccountByIdQuery, ServiceAccountModel?>(
            new GetServiceAccountByIdQuery(id), cancellationToken);

    /// <summary>Every machine principal.</summary>
    /// <remarks>
    /// Unfiltered by default, so the platform's own account is listed. "Which machines can act here" is a question
    /// asked in an incident, and an answer that leaves out the most privileged principal is worse than none.
    /// </remarks>
    [Operation<ListServiceAccountsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use serviceAccountsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<ServiceAccountModel>> GetServiceAccountsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        bool? requiresDelegation = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListServiceAccountsQuery, PagedResult<ServiceAccountModel>>(
            new ListServiceAccountsQuery(search, status, requiresDelegation, page, pageSize),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>serviceAccounts</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListServiceAccountsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ServiceAccountModel>> GetServiceAccountsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        bool? requiresDelegation = null)
    {
        var page = await mediator.SendAsync<ListServiceAccountsPageQuery, Page<ServiceAccountModel>>(
            new ListServiceAccountsPageQuery(new ListServiceAccountsQuery(search, status, requiresDelegation), paging),
            cancellationToken);

        return new PageConnection<ServiceAccountModel>(page);
    }
}
