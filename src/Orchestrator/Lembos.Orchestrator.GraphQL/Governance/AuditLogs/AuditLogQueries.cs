using DispatchR;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.GraphQL.Common;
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
    [UseOffsetPaging(IncludeTotalCount = true)]
    public static async Task<CollectionSegment<AuditLogEntryModel>> GetAuditLogAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        Guid? entityId = null,
        string? entityType = null,
        string? eventName = null,
        Guid? actorId = null,
        ActorType? actorType = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? subjectType = null,
        Guid? subjectId = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListAuditLogQuery, PagedResult<AuditLogEntryModel>>(
            new ListAuditLogQuery(
                entityId, entityType, eventName, actorId, actorType, from, to, subjectType, subjectId, page, pageSize),
            cancellationToken);

        return result.ToSegment();
    }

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
