using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.GraphQL.Common;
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
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use executionTargetsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<ExecutionTargetModel>> GetExecutionTargetsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        string? provider = null,
        string? type = null,
        string? capability = null,
        IReadOnlyList<Guid>? ownerIds = null,
        Guid? parentId = null,
        Guid? credentialId = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListExecutionTargetsQuery, PagedResult<ExecutionTargetModel>>(
            new ListExecutionTargetsQuery(
                search, status, provider, type, capability, page, pageSize, OwnerIds: ownerIds, ParentId: parentId,
                CredentialId: credentialId),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>executionTargets</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListExecutionTargetsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ExecutionTargetModel>> GetExecutionTargetsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        string? provider = null,
        string? type = null,
        string? capability = null,
        IReadOnlyList<Guid>? ownerIds = null,
        Guid? parentId = null,
        Guid? credentialId = null)
    {
        var page = await mediator.SendAsync<ListExecutionTargetsPageQuery, Page<ExecutionTargetModel>>(
            new ListExecutionTargetsPageQuery(
                new ListExecutionTargetsQuery(
                    search, status, provider, type, capability, OwnerIds: ownerIds, ParentId: parentId,
                    CredentialId: credentialId),
                paging),
            cancellationToken);

        return new PageConnection<ExecutionTargetModel>(page);
    }
}
