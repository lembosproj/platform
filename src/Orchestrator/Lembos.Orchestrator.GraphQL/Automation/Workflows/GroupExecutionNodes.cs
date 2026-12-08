using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Users;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

[ObjectType<GroupExecutionDto>]
public static partial class GroupExecutionNode
{
    [Operation<ListOutputsMadeByQuery>]
    public static async Task<IReadOnlyList<OutputValueDto>> GetOutputsAsync(
        [Parent] GroupExecutionDto execution,
        IOutputsByGroupExecutionIdDataLoader outputsByGroupExecutionId,
        CancellationToken cancellationToken) =>
        await outputsByGroupExecutionId.LoadAsync(execution.Id, cancellationToken) ?? [];
}

[ObjectType<StepApprovalDto>]
public static partial class StepApprovalNode
{
    /// <summary>
    /// Only people approve, so the approver is always a user. Null when that user no longer exists.
    /// </summary>
    [FieldPermission(PermissionNames.AutomationWorkflowsRead)]
    public static async Task<ActorDto?> GetApprovedByAsync(
        [Parent] StepApprovalDto approval,
        IUserByIdDataLoader userById,
        CancellationToken cancellationToken) =>
        await userById.LoadAsync(approval.ApprovedById, cancellationToken) is { } user
            ? new ActorDto(user.Id, user.Name, ActorType.User)
            : null;
}

[ObjectType<GroupExecutionSummaryDto>]
public static partial class GroupExecutionSummaryNode;

internal static class GroupExecutionDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<OutputValueDto>>> GetOutputsByGroupExecutionIdAsync(
        IReadOnlyList<Guid> keys,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListOutputsMadeByQuery, IReadOnlyDictionary<Guid, IReadOnlyList<OutputValueDto>>>(
            new ListOutputsMadeByQuery(keys), cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>> GetGroupExecutionSummaryByIdAsync(
        IReadOnlyList<Guid> keys,
        IGroupExecutionReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetSummariesAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>> GetLatestGroupExecutionByInstanceIdAsync(
        IReadOnlyList<Guid> keys,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListLatestGroupExecutionsAtQuery, IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>>(
            new ListLatestGroupExecutionsAtQuery(keys), cancellationToken);
}

[QueryType]
public static partial class GroupExecutionQueries
{
    [Operation<ListFailingGroupExecutionsQuery>]
    public static async Task<IReadOnlyList<GroupExecutionSummaryDto>> GetFailingGroupExecutionsAsync(
        IReadOnlyList<Guid> ownerIds,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListFailingGroupExecutionsQuery, IReadOnlyList<GroupExecutionSummaryDto>>(
            new ListFailingGroupExecutionsQuery(ownerIds), cancellationToken);

    [Operation<ListDriftChecksPastRetentionQuery>]
    public static async Task<IReadOnlyList<Guid>> GetDriftChecksPastRetentionAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int take = Paging.DefaultPageSize) =>
        await mediator.SendAsync<ListDriftChecksPastRetentionQuery, IReadOnlyList<Guid>>(
            new ListDriftChecksPastRetentionQuery(take), cancellationToken);

    [Operation<ListDriftChecksDueQuery>]
    public static async Task<IReadOnlyList<DriftCheckDueDto>> GetDriftChecksDueAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int take = Paging.DefaultPageSize) =>
        await mediator.SendAsync<ListDriftChecksDueQuery, IReadOnlyList<DriftCheckDueDto>>(
            new ListDriftChecksDueQuery(take), cancellationToken);

    [Operation<ListQuietGroupExecutionsQuery>]
    public static async Task<IReadOnlyList<QuietGroupExecutionDto>> GetQuietGroupExecutionsAsync(
        DateTimeOffset quietSince,
        IMediator mediator,
        CancellationToken cancellationToken,
        int take = Paging.DefaultPageSize) =>
        await mediator.SendAsync<ListQuietGroupExecutionsQuery, IReadOnlyList<QuietGroupExecutionDto>>(
            new ListQuietGroupExecutionsQuery(quietSince, take), cancellationToken);

    [Operation<ListStepTranscriptsPastRetentionQuery>]
    public static async Task<IReadOnlyList<StepExecutionKeyDto>> GetStepTranscriptsPastRetentionAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int take = Paging.DefaultPageSize) =>
        await mediator.SendAsync<ListStepTranscriptsPastRetentionQuery, IReadOnlyList<StepExecutionKeyDto>>(
            new ListStepTranscriptsPastRetentionQuery(take), cancellationToken);

    [Operation<ListGroupExecutionsDeployingArtifactQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use groupExecutionsDeployingArtifactConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<GroupExecutionSummaryDto>> GetGroupExecutionsDeployingArtifactAsync(
        Guid artifactId,
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListGroupExecutionsDeployingArtifactQuery, PagedResult<GroupExecutionSummaryDto>>(
            new ListGroupExecutionsDeployingArtifactQuery(artifactId, page, pageSize), cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>groupExecutionsDeployingArtifact</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListGroupExecutionsDeployingArtifactPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<GroupExecutionSummaryDto>> GetGroupExecutionsDeployingArtifactConnectionAsync(
        PagingArguments paging,
        Guid artifactId,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var page = await mediator
            .SendAsync<ListGroupExecutionsDeployingArtifactPageQuery, Page<GroupExecutionSummaryDto>>(
                new ListGroupExecutionsDeployingArtifactPageQuery(
                    new ListGroupExecutionsDeployingArtifactQuery(artifactId),
                    paging),
                cancellationToken);

        return new PageConnection<GroupExecutionSummaryDto>(page);
    }
}
