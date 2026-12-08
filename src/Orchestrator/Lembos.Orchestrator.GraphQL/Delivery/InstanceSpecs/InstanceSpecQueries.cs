using DispatchR;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;

[QueryType]
public static partial class InstanceSpecQueries
{
    [Operation<GetInstanceSpecByIdQuery>]
    public static async Task<InstanceSpecModel?> GetInstanceSpecAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceSpecByIdQuery, InstanceSpecModel?>(
            new GetInstanceSpecByIdQuery(id), cancellationToken);

    /// <summary>
    /// What a spec version's inputs come to in one environment it runs in, or in one slot of it. Every layer, the
    /// blueprint's answers and its defaults are resolved as a placement there would resolve them. Null when the version
    /// does not run there.
    /// </summary>
    [Operation<GetInstanceSpecVersionValuesQuery>]
    public static async Task<SpecVersionValuesDto?> GetInstanceSpecVersionValuesAsync(
        Guid id,
        Guid versionId,
        Guid environmentId,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? slotName = null) =>
        await mediator.SendAsync<GetInstanceSpecVersionValuesQuery, SpecVersionValuesDto?>(
            new GetInstanceSpecVersionValuesQuery(id, versionId, environmentId, slotName), cancellationToken);

    [Operation<GetInstanceSpecForResourceQuery>]
    public static async Task<InstanceSpecModel?> GetInstanceSpecForResourceAsync(
        Guid resourceId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceSpecForResourceQuery, InstanceSpecModel?>(
            new GetInstanceSpecForResourceQuery(resourceId), cancellationToken);

    [Operation<GetInstanceSpecForComponentQuery>]
    public static async Task<InstanceSpecModel?> GetInstanceSpecForComponentAsync(
        Guid componentId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceSpecForComponentQuery, InstanceSpecModel?>(
            new GetInstanceSpecForComponentQuery(componentId), cancellationToken);

    /// <summary>
    /// What a spec version may read from: the entries this component declares a dependency on, each with the outputs
    /// its blueprint publishes. The editor's picker uses it, so nobody can type a misspelled output key.
    /// </summary>
    [PortalOnly]
    [Operation<ListComponentDependencyOutputsQuery>]
    public static async Task<IReadOnlyList<DependencyTargetDto>> GetComponentDependencyOutputsAsync(
        Guid componentId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListComponentDependencyOutputsQuery, IReadOnlyList<DependencyTargetDto>>(
            new ListComponentDependencyOutputsQuery(componentId), cancellationToken);
}
