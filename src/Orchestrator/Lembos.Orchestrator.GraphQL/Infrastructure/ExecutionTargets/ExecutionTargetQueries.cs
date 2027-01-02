using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

[QueryType]
public static partial class ExecutionTargetQueries
{
    [Operation<GetExecutionTargetByIdQuery>]
    public static async Task<ExecutionTargetModel?> GetExecutionTargetAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetExecutionTargetByIdQuery, ExecutionTargetModel?>(
            new GetExecutionTargetByIdQuery(id), cancellationToken);

    /// <summary>
    /// What is built on a target, and so whether its place can change. Null when there is no such target.
    /// </summary>
    [Operation<GetExecutionTargetUseQuery>]
    public static async Task<ExecutionTargetUseModel?> GetExecutionTargetUseAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetExecutionTargetUseQuery, ExecutionTargetUseModel?>(
            new GetExecutionTargetUseQuery(id), cancellationToken);

    /// <summary>
    /// Every type of target with the rules the platform enforces: its provider, whether it takes a region, the ways to
    /// authenticate to it and the credential types each way takes. A form offers exactly what that type accepts.
    /// </summary>
    [Operation<ListExecutionTargetTypesQuery>]
    public static async Task<IReadOnlyList<ExecutionTargetTypeRulesModel>> GetExecutionTargetTypesAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListExecutionTargetTypesQuery, IReadOnlyList<ExecutionTargetTypeRulesModel>>(
            new ListExecutionTargetTypesQuery(), cancellationToken);

    /// <summary>
    /// One execution target by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetExecutionTargetByNameQuery>]
    public static async Task<ExecutionTargetModel?> GetExecutionTargetByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetExecutionTargetByNameQuery, ExecutionTargetModel?>(
            new GetExecutionTargetByNameQuery(name), cancellationToken);

    /// <summary>
    /// Every execution target matching the filters. <c>capability</c> is the routing key: work is placed only on a
    /// target that declares what the work needs.
    /// </summary>
    /// <param name="parentId">Only the targets generated through this registered target.</param>
    /// <param name="credentialId">Only the targets that authenticate with this credential.</param>
    [Operation<ListExecutionTargetsQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ExecutionTargetModel>> GetExecutionTargetsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListExecutionTargetsFilter), nameof(ListExecutionTargetsFilter.Status))] string? status = null,
        [AcceptedValues(typeof(ListExecutionTargetsFilter), nameof(ListExecutionTargetsFilter.Provider))] string? provider = null,
        [AcceptedValues(typeof(ListExecutionTargetsFilter), nameof(ListExecutionTargetsFilter.Type))] string? type = null,
        string? capability = null,
        IReadOnlyList<Guid>? ownerIds = null,
        Guid? parentId = null,
        Guid? credentialId = null)
    {
        var page = await mediator.SendAsync<ListExecutionTargetsQuery, Page<ExecutionTargetModel>>(
            new ListExecutionTargetsQuery(
                new ListExecutionTargetsFilter(
                    search, status, provider, type, capability, OwnerIds: ownerIds, ParentId: parentId,
                    CredentialId: credentialId),
                paging),
            cancellationToken);

        return new PageConnection<ExecutionTargetModel>(page);
    }
}
