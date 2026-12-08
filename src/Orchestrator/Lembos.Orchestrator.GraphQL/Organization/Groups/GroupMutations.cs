using DispatchR;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Groups;

/// <remarks>Every mutation's payload holds the group, re-read by the id in its input (see ADR009).</remarks>
[MutationType]
public static partial class GroupMutations
{
    [Operation<CreateGroupCommand>]
    public static Task<GroupPayload> CreateGroupAsync(
        CreateGroupCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateGroupCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<UpdateGroupNameCommand>]
    public static Task<GroupPayload> UpdateGroupNameAsync(
        UpdateGroupNameCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateGroupNameCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<UpdateGroupDescriptionCommand>]
    public static Task<GroupPayload> UpdateGroupDescriptionAsync(
        UpdateGroupDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateGroupDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<ReplaceGroupTagsCommand>]
    public static Task<GroupPayload> ReplaceGroupTagsAsync(
        ReplaceGroupTagsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReplaceGroupTagsCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<ReplaceGroupLinksCommand>]
    public static Task<GroupPayload> ReplaceGroupLinksAsync(
        ReplaceGroupLinksCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReplaceGroupLinksCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    /// <summary>Moves the group under another parent, or makes it top-level when the parent is null.</summary>
    [Operation<ChangeGroupParentCommand>]
    public static Task<GroupPayload> ChangeGroupParentAsync(
        ChangeGroupParentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeGroupParentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<AddGroupMemberCommand>]
    public static Task<GroupPayload> AddGroupMemberAsync(
        AddGroupMemberCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AddGroupMemberCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<RemoveGroupMemberCommand>]
    public static Task<GroupPayload> RemoveGroupMemberAsync(
        RemoveGroupMemberCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveGroupMemberCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<ArchiveGroupCommand>]
    public static Task<GroupPayload> ArchiveGroupAsync(
        ArchiveGroupCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveGroupCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);

    [Operation<RestoreGroupCommand>]
    public static Task<GroupPayload> RestoreGroupAsync(
        RestoreGroupCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreGroupCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, GroupPayload.Of, GroupPayload.Refused);
    private static async Task<GroupModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetGroupByIdQuery, GroupModel?>(
            new GetGroupByIdQuery(id), cancellationToken);
}

public sealed record GroupPayload(GroupModel? Group, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static GroupPayload Of(GroupModel? group) => new(group, []);

    internal static GroupPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
