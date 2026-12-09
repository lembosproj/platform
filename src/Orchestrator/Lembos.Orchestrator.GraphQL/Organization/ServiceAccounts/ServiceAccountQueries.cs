using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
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
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ServiceAccountModel>> GetServiceAccountsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListServiceAccountsFilter), nameof(ListServiceAccountsFilter.Status))] string? status = null,
        bool? requiresDelegation = null)
    {
        var page = await mediator.SendAsync<ListServiceAccountsQuery, Page<ServiceAccountModel>>(
            new ListServiceAccountsQuery(new ListServiceAccountsFilter(search, status, requiresDelegation), paging),
            cancellationToken);

        return new PageConnection<ServiceAccountModel>(page);
    }
}
