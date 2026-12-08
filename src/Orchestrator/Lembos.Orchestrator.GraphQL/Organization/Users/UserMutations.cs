using DispatchR;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Users;

/// <remarks>
/// Most mutations' payloads hold the user, re-read by the id in its input (see ADR009). In directory-sourced mode
/// (ADR010), a write to a field the directory owns is refused with <c>FORBIDDEN</c>, which names the field.
/// </remarks>
[MutationType]
public static partial class UserMutations
{
    [Operation<InviteUserCommand>]
    public static Task<UserPayload> InviteUserAsync(
        InviteUserCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<InviteUserCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<RegisterUserCommand>]
    public static Task<UserPayload> RegisterUserAsync(
        RegisterUserCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RegisterUserCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    /// <summary>Changes the user's display name. Refused when the directory owns it.</summary>
    [Operation<UpdateUserNameCommand>]
    public static Task<UserPayload> UpdateUserNameAsync(
        UpdateUserNameCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateUserNameCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<UpdateUserDescriptionCommand>]
    public static Task<UserPayload> UpdateUserDescriptionAsync(
        UpdateUserDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateUserDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    /// <summary>Changes the user's email address. Refused when the directory owns it.</summary>
    [Operation<ChangeUserEmailCommand>]
    public static Task<UserPayload> ChangeUserEmailAsync(
        ChangeUserEmailCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeUserEmailCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<ReplaceUserTagsCommand>]
    public static Task<UserPayload> ReplaceUserTagsAsync(
        ReplaceUserTagsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReplaceUserTagsCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<ReplaceUserLinksCommand>]
    public static Task<UserPayload> ReplaceUserLinksAsync(
        ReplaceUserLinksCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReplaceUserLinksCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<ActivateUserCommand>]
    public static Task<UserPayload> ActivateUserAsync(
        ActivateUserCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ActivateUserCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<ArchiveUserCommand>]
    public static Task<UserPayload> ArchiveUserAsync(
        ArchiveUserCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveUserCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<ResendUserInvitationCommand>]
    public static Task<UserPayload> ResendUserInvitationAsync(
        ResendUserInvitationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ResendUserInvitationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<RecordFirstSignInCommand>]
    public static Task<IdPayload> RecordFirstSignInAsync(
        RecordFirstSignInCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordFirstSignInCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RecordDirectoryDepartureCommand>]
    public static Task<IdPayload> RecordDirectoryDepartureAsync(
        RecordDirectoryDepartureCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordDirectoryDepartureCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    /// <summary>Returns the id alone, because the caller is the Identity sync, which shows nothing.</summary>
    [Operation<ConfirmUserAccessSyncedCommand>]
    public static Task<IdPayload> ConfirmUserAccessSyncedAsync(
        ConfirmUserAccessSyncedCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<ConfirmUserAccessSyncedCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RestoreUserCommand>]
    public static Task<UserPayload> RestoreUserAsync(
        RestoreUserCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreUserCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<AssignRoleToUserCommand>]
    public static Task<UserPayload> AssignRoleToUserAsync(
        AssignRoleToUserCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AssignRoleToUserCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);

    [Operation<RemoveRoleFromUserCommand>]
    public static Task<UserPayload> RemoveRoleFromUserAsync(
        RemoveRoleFromUserCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveRoleFromUserCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, UserPayload.Of, UserPayload.Refused);
    private static async Task<UserModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetUserByIdQuery, UserModel?>(
            new GetUserByIdQuery(id), cancellationToken);
}

public sealed record UserPayload(UserModel? User, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static UserPayload Of(UserModel? user) => new(user, []);

    internal static UserPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
