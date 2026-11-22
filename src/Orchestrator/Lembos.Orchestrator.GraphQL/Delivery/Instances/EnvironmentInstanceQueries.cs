using DispatchR;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

[QueryType]
public static partial class EnvironmentInstanceQueries
{
    [Operation<GetEnvironmentInstanceByIdQuery>]
    public static async Task<SlotInstanceModel?> GetEnvironmentInstanceAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentInstanceByIdQuery, SlotInstanceModel?>(
            new GetEnvironmentInstanceByIdQuery(id), cancellationToken);

    /// <summary>
    /// Environment instances that are not built as their version asks: foundations and slots alike, each out of date on
    /// its own. This is the estate's work queue on the environment layer.
    /// </summary>
    [Operation<ListOutOfDateEnvironmentInstancesQuery>]
    public static async Task<IReadOnlyList<EnvironmentInstanceModel>> GetOutOfDateEnvironmentInstancesAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        IReadOnlyList<Guid>? ownerIds = null) =>
        await mediator
            .SendAsync<ListOutOfDateEnvironmentInstancesQuery, IReadOnlyList<EnvironmentInstanceModel>>(
                new ListOutOfDateEnvironmentInstancesQuery(ownerIds), cancellationToken);
}
