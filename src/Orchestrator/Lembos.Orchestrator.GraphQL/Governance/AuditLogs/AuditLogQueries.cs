using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Governance.AuditLogs;

/// <remarks>
/// Entries come only from domain events, in the same transaction as the change they record. Nothing may add one by
/// hand. The one write is retention removing what is due, which itself leaves an entry
/// (<see cref="AuditLogMutations"/>).
/// </remarks>
[QueryType]
public static partial class AuditLogQueries
{
    [Operation<ListAuditLogQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<AuditLogEntryModel>> GetAuditLogAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        Guid? entityId = null,
        string? entityType = null,
        IReadOnlyList<string>? eventNames = null,
        Guid? actorId = null,
        ActorType? actorType = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? subjectType = null,
        Guid? subjectId = null,
        string? search = null)
    {
        var page = await mediator.SendAsync<ListAuditLogQuery, Page<AuditLogEntryModel>>(
            new ListAuditLogQuery(
                new ListAuditLogFilter(
                    entityId, entityType, eventNames, actorId, actorType, from, to, subjectType, subjectId,
                    Search: search),
                paging),
            cancellationToken);

        return new PageConnection<AuditLogEntryModel>(page);
    }

    [PortalOnly]
    [Operation<ListAuditEventCountsQuery>]
    public static async Task<IReadOnlyList<AuditEventCountDto>> GetAuditEventCountsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        Guid? entityId = null,
        string? entityType = null,
        Guid? actorId = null,
        ActorType? actorType = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? subjectType = null,
        Guid? subjectId = null) =>
        await mediator.SendAsync<ListAuditEventCountsQuery, IReadOnlyList<AuditEventCountDto>>(
            new ListAuditEventCountsQuery(entityId, entityType, actorId, actorType, from, to, subjectType, subjectId),
            cancellationToken);

    [Operation<GetAuditRetentionQuery>]
    public static async Task<AuditRetentionModel> GetAuditRetentionAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetAuditRetentionQuery, AuditRetentionModel>(
            new GetAuditRetentionQuery(), cancellationToken);

    [Operation<ListAuditEntriesPastRetentionQuery>]
    public static async Task<IReadOnlyList<Guid>> GetAuditEntriesPastRetentionAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int take = AuditRetention.MaxBatch) =>
        await mediator.SendAsync<ListAuditEntriesPastRetentionQuery, IReadOnlyList<Guid>>(
            new ListAuditEntriesPastRetentionQuery(take), cancellationToken);
}
