using DispatchR;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Groups;

/// <remarks>Every mutation returns the group, re-read by the id in its input (see ADR009).</remarks>
[MutationType]
public static partial class GroupMutations
{
    [Operation<CreateGroupCommand>]
    public static async Task<GroupModel?> CreateGroupAsync(
        CreateGroupCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateGroupCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<UpdateGroupNameCommand>]
    public static async Task<GroupModel?> UpdateGroupNameAsync(
        UpdateGroupNameCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateGroupNameCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateGroupDescriptionCommand>]
    public static async Task<GroupModel?> UpdateGroupDescriptionAsync(
        UpdateGroupDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateGroupDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReplaceGroupTagsCommand>]
    public static async Task<GroupModel?> ReplaceGroupTagsAsync(
        ReplaceGroupTagsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceGroupTagsCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReplaceGroupLinksCommand>]
    public static async Task<GroupModel?> ReplaceGroupLinksAsync(
        ReplaceGroupLinksCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceGroupLinksCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Moves the group under another parent, or makes it top-level when the parent is null.</summary>
    [Operation<ChangeGroupParentCommand>]
    public static async Task<GroupModel?> ChangeGroupParentAsync(
        ChangeGroupParentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeGroupParentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<AddGroupMemberCommand>]
    public static async Task<GroupModel?> AddGroupMemberAsync(
        AddGroupMemberCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AddGroupMemberCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveGroupMemberCommand>]
    public static async Task<GroupModel?> RemoveGroupMemberAsync(
        RemoveGroupMemberCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveGroupMemberCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ArchiveGroupCommand>]
    public static async Task<GroupModel?> ArchiveGroupAsync(
        ArchiveGroupCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveGroupCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreGroupCommand>]
    public static async Task<GroupModel?> RestoreGroupAsync(
        RestoreGroupCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreGroupCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<GroupModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetGroupByIdQuery, GroupModel?>(
            new GetGroupByIdQuery(id), cancellationToken);
}
