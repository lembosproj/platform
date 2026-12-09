using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Credentials;

/// <summary>The credential read fields. None of them carries a secret.</summary>
[QueryType]
public static partial class CredentialQueries
{
    [Operation<GetCredentialByIdQuery>]
    public static async Task<CredentialModel?> GetCredentialAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetCredentialByIdQuery, CredentialModel?>(
            new GetCredentialByIdQuery(id), cancellationToken);

    /// <summary>Every credential matching the filters, ordered by name.</summary>
    /// <param name="provider">A provider, to narrow to the types it groups.</param>
    /// <param name="usableByOwnerId">
    /// Only the credentials that something this group owns may use: the group's own and its ancestors'.
    /// </param>
    [Operation<ListCredentialsQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<CredentialModel>> GetCredentialsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListCredentialsFilter), nameof(ListCredentialsFilter.Type))] string? type = null,
        [AcceptedValues(typeof(ListCredentialsFilter), nameof(ListCredentialsFilter.Purpose))] string? purpose = null,
        [AcceptedValues(typeof(ListCredentialsFilter), nameof(ListCredentialsFilter.Provider))] string? provider = null,
        Guid? usableByOwnerId = null)
    {
        var page = await mediator.SendAsync<ListCredentialsQuery, Page<CredentialModel>>(
            new ListCredentialsQuery(
                new ListCredentialsFilter(search, type, purpose, Provider: provider, UsableByOwnerId: usableByOwnerId),
                paging),
            cancellationToken);

        return new PageConnection<CredentialModel>(page);
    }
}
