using DispatchR;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Users;

/// <remarks>
/// Most mutations return the user, re-read by the id in its input (see ADR009). In directory-sourced mode (ADR010), a
/// write to a field the directory owns is refused with <c>FORBIDDEN</c>, which names the field.
/// </remarks>
[MutationType]
public static partial class UserMutations
{
    [Operation<InviteUserCommand>]
    public static async Task<UserModel?> InviteUserAsync(
        InviteUserCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<InviteUserCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RegisterUserCommand>]
    public static async Task<UserModel?> RegisterUserAsync(
        RegisterUserCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RegisterUserCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes the user's display name. Refused when the directory owns it.</summary>
    [Operation<UpdateUserNameCommand>]
    public static async Task<UserModel?> UpdateUserNameAsync(
        UpdateUserNameCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateUserNameCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateUserDescriptionCommand>]
    public static async Task<UserModel?> UpdateUserDescriptionAsync(
        UpdateUserDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateUserDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes the user's email address. Refused when the directory owns it.</summary>
    [Operation<ChangeUserEmailCommand>]
    public static async Task<UserModel?> ChangeUserEmailAsync(
        ChangeUserEmailCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeUserEmailCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReplaceUserTagsCommand>]
    public static async Task<UserModel?> ReplaceUserTagsAsync(
        ReplaceUserTagsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceUserTagsCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReplaceUserLinksCommand>]
    public static async Task<UserModel?> ReplaceUserLinksAsync(
        ReplaceUserLinksCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceUserLinksCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ActivateUserCommand>]
    public static async Task<UserModel?> ActivateUserAsync(
        ActivateUserCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ActivateUserCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ArchiveUserCommand>]
    public static async Task<UserModel?> ArchiveUserAsync(
        ArchiveUserCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveUserCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ResendUserInvitationCommand>]
    public static async Task<UserModel?> ResendUserInvitationAsync(
        ResendUserInvitationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ResendUserInvitationCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RecordFirstSignInCommand>]
    public static async Task<Guid> RecordFirstSignInAsync(
        RecordFirstSignInCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordFirstSignInCommand, Guid>(input, cancellationToken);

    [Operation<RecordDirectoryDepartureCommand>]
    public static async Task<Guid> RecordDirectoryDepartureAsync(
        RecordDirectoryDepartureCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordDirectoryDepartureCommand, Guid>(input, cancellationToken);

    /// <summary>Returns the id alone, because the caller is the Identity sync, which shows nothing.</summary>
    [Operation<ConfirmUserAccessSyncedCommand>]
    public static async Task<Guid> ConfirmUserAccessSyncedAsync(
        ConfirmUserAccessSyncedCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ConfirmUserAccessSyncedCommand, Guid>(input, cancellationToken);

    [Operation<RestoreUserCommand>]
    public static async Task<UserModel?> RestoreUserAsync(
        RestoreUserCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreUserCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<AssignRoleToUserCommand>]
    public static async Task<UserModel?> AssignRoleToUserAsync(
        AssignRoleToUserCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AssignRoleToUserCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveRoleFromUserCommand>]
    public static async Task<UserModel?> RemoveRoleFromUserAsync(
        RemoveRoleFromUserCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveRoleFromUserCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<UserModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetUserByIdQuery, UserModel?>(
            new GetUserByIdQuery(id), cancellationToken);
}
