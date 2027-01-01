using DispatchR;
using Lembos.Orchestrator.Application.Delivery.Overview;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Overview;

[QueryType]
public static partial class EntityOverviewQueries
{
    /// <summary>
    /// A component in one answer: what it is, who owns it, where it runs, whether it is up to date or has drifted there,
    /// and its latest work. Read this first, and the longer lists only for what it does not say.
    /// </summary>
    [Operation<GetComponentOverviewQuery>]
    public static async Task<EntityOverviewModel?> GetComponentOverviewAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetComponentOverviewQuery, EntityOverviewModel?>(
            new GetComponentOverviewQuery(id), cancellationToken);

    /// <summary>
    /// A resource in one answer: what it is, who owns it, where it runs, whether it is up to date or has drifted there,
    /// and its latest work. Read this first, and the longer lists only for what it does not say.
    /// </summary>
    [Operation<GetResourceOverviewQuery>]
    public static async Task<EntityOverviewModel?> GetResourceOverviewAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetResourceOverviewQuery, EntityOverviewModel?>(
            new GetResourceOverviewQuery(id), cancellationToken);
}
