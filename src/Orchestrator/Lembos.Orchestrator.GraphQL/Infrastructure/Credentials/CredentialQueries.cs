using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.GraphQL.Common;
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
    /// <param name="provider">A <c>CredentialProvider</c>, to narrow to the types it groups.</param>
    /// <param name="usableByOwnerId">
    /// Only the credentials that something this group owns may use: the group's own and its ancestors'.
    /// </param>
    [Operation<ListCredentialsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use credentialsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<CredentialModel>> GetCredentialsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? type = null,
        string? purpose = null,
        string? provider = null,
        Guid? usableByOwnerId = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListCredentialsQuery, PagedResult<CredentialModel>>(
            new ListCredentialsQuery(search, type, purpose, page, pageSize, provider, usableByOwnerId),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>credentials</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListCredentialsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<CredentialModel>> GetCredentialsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? type = null,
        string? purpose = null,
        string? provider = null,
        Guid? usableByOwnerId = null)
    {
        var page = await mediator.SendAsync<ListCredentialsPageQuery, Page<CredentialModel>>(
            new ListCredentialsPageQuery(
                new ListCredentialsQuery(search, type, purpose, Provider: provider, UsableByOwnerId: usableByOwnerId),
                paging),
            cancellationToken);

        return new PageConnection<CredentialModel>(page);
    }
}
