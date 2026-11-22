using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Organization.Users;

/// <summary>
/// User is not an owned entity, because it has no owning Group. So only the permission layer gates these handlers.
/// Reach applies to what a principal owns, and a principal does not own people.
/// </summary>
internal static class UserHandlers
{
    internal const string EntityType = "User";

    internal static async ValueTask<User> LoadAsync(IUserRepository repository, Guid id, CancellationToken ct) =>
        await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);
}

/// <summary>
/// Creates the User aggregate in the <c>Invited</c> status. Creating the matching Identity account is a separate,
/// durable step, because the Orchestrator owns platform business state and never writes authentication state.
/// </summary>
/// <remarks>
/// Refused when the platform gets its people from a directory. There is nothing to invite, because membership of the
/// directory <em>is</em> the invitation. An invited user that the directory does not list would never be provisioned.
/// They would stay in <c>Invited</c> forever with no account to accept with, and the first sync would archive them as
/// a leaver.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationUsersInvite)]
[DirectoryOwned("Platform membership")]
public sealed record InviteUserCommand(
    string Name,
    string Email,
    string? Description = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null) : ICommand<InviteUserCommand>;

internal sealed class InviteUserCommandHandler(
    IUserRepository repository,
    IRoleRepository roles,
    UserManagementConfig userManagement,
    ICurrentPrincipal principal) : IRequestHandler<InviteUserCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(InviteUserCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        // Email is the identity the Identity Server keys accounts on, so a duplicate here would
        // produce two platform users racing for one account.
        if (await repository.GetByEmailAsync(request.Email, cancellationToken) is not null)
            throw new OrchestratorDomainException($"A user with email '{request.Email}' already exists.");

        var user = new User(
            request.Name,
            request.Email,
            request.Description,
            request.Tags,
            RequestMapping.ToLinks(request.Links),
            actorId);

        // A starting point an administrator changes as they would any other role, so nobody accepts an invitation into
        // a Portal with nothing in it.
        if (userManagement.DefaultRoleName is { } name && await roles.GetByNameAsync(name, cancellationToken) is { } role)
            user.AssignRole(role, actorId);

        repository.Add(user);
        return user.Id;
    }
}

/// <summary>
/// Creates the User aggregate for an account that registered itself through an external provider, under the
/// identifier Identity already gave it.
/// </summary>
/// <remarks>
/// Separate from <see cref="InviteUserCommand"/> because the two are different events. An invitation is an
/// administrator asking someone to join, and it leaves the user <c>Invited</c> until they accept. A self-registration
/// is someone who has already proved their address to a trusted provider and signed in, so the account is Active when
/// it arrives.
/// <para>
/// It carries the id, which an invitation does not. The account exists in Identity first, and the token's <c>sub</c>
/// is that id. So the Orchestrator has to use that id and not mint its own. Otherwise the same person has two
/// identifiers, and nothing a signed-in caller writes can find its own author.
/// </para>
/// </remarks>
/// <param name="AvatarUrl">Their picture in the directory, if it publishes one.</param>
/// <param name="ProfileUrl">Their page in the directory, so a reader can get from a name to the person.</param>
/// <param name="Roles">
/// The roles the directory confers, by name, and the <em>whole</em> set of them.
/// </param>
[RequiresPermission(InternalPermissionNames.Directory.People)]
public sealed record RegisterUserCommand(
    Guid Id,
    string Name,
    string Email,
    string? AvatarUrl = null,
    string? ProfileUrl = null,
    IReadOnlyList<string>? Roles = null) : ICommand<RegisterUserCommand>;

internal sealed class RegisterUserCommandHandler(
    IUserRepository repository,
    IRoleRepository roles,
    UserManagementConfig userManagement,
    ICurrentPrincipal principal) : IRequestHandler<RegisterUserCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RegisterUserCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        // ── An upsert, not an insert ──
        // Idempotent by identifier, which it can be precisely because the identifier comes from Identity
        // rather than being minted here. What it does on a second call changed with the enrichment: a
        // redelivery used to return early, which was right while the directory only told us that somebody
        // exists. It now also tells us what they are called, where their picture is and what they may do, and
        // those change while a person stays the same — so this brings the record up to date instead.
        var existing = await repository.GetWithRolesAsync(request.Id, cancellationToken);

        if (existing is not null)
        {
            await ReconcileAsync(existing, request, actorId, cancellationToken);
            repository.Update(existing);
            return existing.Id;
        }

        // Still checked separately: the same address arriving under a different id means two Identity
        // accounts for one person, which is a real conflict rather than a redelivery.
        if (await repository.GetByEmailAsync(request.Email, cancellationToken) is not null)
            throw new OrchestratorDomainException($"A user with email '{request.Email}' already exists.");

        var user = User.CreateSelfRegistered(request.Id, request.Name, request.Email, actorId);

        user.ReplaceLinks(DirectoryLinks(request), actorId);
        await ReconcileRolesAsync(user, WithDefault(request.Roles ?? []), actorId, cancellationToken);

        repository.Add(user);
        return user.Id;
    }

    /// <summary>
    /// Brings an existing record back into agreement with what the directory now says.
    /// </summary>
    /// <remarks>
    /// Each field is written only when it differs, so a run that changes nothing writes nothing. That keeps the
    /// question "who was modified last night" answerable from the audit trail, not from the sync's own logs.
    /// </remarks>
    private async Task ReconcileAsync(
        User user,
        RegisterUserCommand request,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(user.Name, request.Name, StringComparison.Ordinal))
            user.UpdateName(request.Name, actorId);

        if (!string.Equals(user.Email, request.Email, StringComparison.OrdinalIgnoreCase))
            user.ChangeEmail(request.Email, actorId);

        var links = DirectoryLinks(request);

        if (!user.Links.Select(link => link.Url).SequenceEqual(links.Select(link => link.Url), StringComparer.Ordinal))
            user.ReplaceLinks(links, actorId);

        // Only when the caller speaks for roles. None is a sign-in's arrival, which knows nothing of them and must not
        // undo what a read of the directory already conferred; an empty set is the directory's answer only where it owns
        // roles, and there it still leaves the default role.
        if (request.Roles is { } conferred && (userManagement.DirectoryOwnsRoles || conferred.Count > 0))
        {
            await ReconcileRolesAsync(
                user, userManagement.DirectoryOwnsRoles ? WithDefault(conferred) : conferred, actorId, cancellationToken);
        }
    }

    /// <summary>The roles the directory confers, and also the role every person starts with.</summary>
    private IReadOnlyList<string> WithDefault(IReadOnlyList<string> conferred) =>
        userManagement.DefaultRoleName is { } name ? [.. conferred, name] : conferred;

    /// <summary>
    /// Makes the user hold exactly <paramref name="conferred"/>.
    /// </summary>
    /// <remarks>
    /// It works in both directions, because the set is authoritative. A role added by hand is removed again, and so is
    /// a role the directory stopped conferring. That is the whole meaning of the platform contract that binds a group
    /// to a role. The commands that would grant a role by hand are refused in this mode, so the removal here is a
    /// correction and not a conflict. The caller decides whether a set is authoritative at all: a set with nothing
    /// bound is silence, not an instruction.
    /// </remarks>
    private async Task ReconcileRolesAsync(
        User user,
        IReadOnlyList<string> conferred,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var wanted = new List<Role>();

        foreach (var name in conferred.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Missing rather than refused: the roles are seeded, so a name that resolves to nothing is a
            // binding naming something this platform does not have. Refusing the whole registration over it
            // would stop the person being onboarded at all.
            //
            // A role only a machine may hold is skipped on the same reasoning. The worker refuses to start with
            // a binding that names one, so arriving here means the role was re-scoped since; refusing would
            // stop the whole group being onboarded over a grant the person could never have held anyway.
            if (await roles.GetByNameAsync(name, cancellationToken) is { IsMachineOnly: false } role)
                wanted.Add(role);
        }

        foreach (var role in wanted.Where(role => user.Roles.All(held => held.Id != role.Id)))
            user.AssignRole(role, actorId);

        foreach (var held in user.Roles.Where(held => wanted.All(role => role.Id != held.Id)).ToList())
            user.RemoveRole(held.Id, actorId);
    }

    /// <summary>
    /// The directory's own links, in the order a reader wants them.
    /// </summary>
    /// <remarks>
    /// Links and not columns on the user, because links are what the model already has for "somewhere else this thing
    /// lives". Also, a platform that later reads a second directory should not need a migration to hold a second type
    /// of profile URL.
    /// </remarks>
    private static List<EntityLink> DirectoryLinks(RegisterUserCommand request)
    {
        var links = new List<EntityLink>();

        if (request.ProfileUrl is { Length: > 0 } profile)
            links.Add(new EntityLink(profile, "Directory profile", null, "profile"));

        if (request.AvatarUrl is { Length: > 0 } avatar)
            links.Add(new EntityLink(avatar, "Avatar", null, "avatar"));

        return links;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
[DirectoryOwned("A user's name")]
public sealed record UpdateUserNameCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateUserNameCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateUserNameCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<UpdateUserNameCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateUserNameCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);
        user.UpdateName(request.Name, principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
public sealed record UpdateUserDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateUserDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateUserDescriptionCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<UpdateUserDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateUserDescriptionCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);
        user.UpdateMetadata(request.Description, principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
[DirectoryOwned("A user's email address")]
public sealed record ChangeUserEmailCommand(Guid Id, string Email)
    : ICommand<ChangeUserEmailCommand>;

internal sealed class ChangeUserEmailCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ChangeUserEmailCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeUserEmailCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);

        var conflicting = await repository.GetByEmailAsync(request.Email, cancellationToken);
        if (conflicting is not null && conflicting.Id != user.Id)
            throw new OrchestratorDomainException($"A user with email '{request.Email}' already exists.");

        user.ChangeEmail(request.Email, principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
public sealed record ReplaceUserTagsCommand(Guid Id, IReadOnlyList<string> Tags)
    : ICommand<ReplaceUserTagsCommand>;

internal sealed class ReplaceUserTagsCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ReplaceUserTagsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ReplaceUserTagsCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);
        user.ReplaceTags(request.Tags, principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
public sealed record ReplaceUserLinksCommand(Guid Id, IReadOnlyList<EntityLinkDto> Links)
    : ICommand<ReplaceUserLinksCommand>;

internal sealed class ReplaceUserLinksCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ReplaceUserLinksCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ReplaceUserLinksCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);
        user.ReplaceLinks(RequestMapping.ToLinks(request.Links), principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
public sealed record ActivateUserCommand(Guid Id) : ICommand<ActivateUserCommand>;

internal sealed class ActivateUserCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ActivateUserCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ActivateUserCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);
        user.Activate(principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
public sealed record ArchiveUserCommand(Guid Id) : ICommand<ArchiveUserCommand>;

internal sealed class ArchiveUserCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ArchiveUserCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveUserCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);
        user.Archive(principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

/// <summary>Records that an invited person has signed in for the first time, which makes them active.</summary>
/// <remarks>
/// The Directory Synchronizer sends it when Identity tells it. It is separate from <see cref="ActivateUserCommand"/>,
/// which is an administrator's decision. Both do the same to the person. Keeping them apart keeps an administrator's
/// authority over people out of the synchronizer's role (ADR006).
/// </remarks>
[RequiresPermission(InternalPermissionNames.Directory.People)]
public sealed record RecordFirstSignInCommand(Guid Id) : ICommand<RecordFirstSignInCommand>;

internal sealed class RecordFirstSignInCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RecordFirstSignInCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordFirstSignInCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);

        // Already active is a redelivered activity's answer, not a refusal (ADR008).
        if (user.Status == PrincipalStatus.Active)
            return user.Id;

        user.Activate(principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

/// <summary>Sends an invited person their invitation again, with a link minted now.</summary>
/// <remarks>
/// It needs the permission that invites. It is refused where a directory owns membership, for the same reasons as
/// <see cref="InviteUserCommand"/>.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationUsersInvite)]
[DirectoryOwned("Platform membership")]
public sealed record ResendUserInvitationCommand(Guid Id) : ICommand<ResendUserInvitationCommand>;

internal sealed class ResendUserInvitationCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ResendUserInvitationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ResendUserInvitationCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);

        user.ResendInvitation(principal.RequirePrincipalId());
        repository.Update(user);
        return user.Id;
    }
}

/// <summary>Records that the directory no longer names a person, which archives them (ADR010).</summary>
/// <remarks>
/// The Directory Synchronizer sends it. It is separate from <see cref="ArchiveUserCommand"/>, which is an
/// administrator's decision, for the same reason as <see cref="RecordFirstSignInCommand"/>.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Directory.People)]
public sealed record RecordDirectoryDepartureCommand(Guid Id) : ICommand<RecordDirectoryDepartureCommand>;

internal sealed class RecordDirectoryDepartureCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RecordDirectoryDepartureCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordDirectoryDepartureCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);

        // Already archived is a redelivered activity's answer, not a refusal (ADR008).
        if (user.Status == PrincipalStatus.Archived)
            return user.Id;

        user.Archive(principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
public sealed record RestoreUserCommand(Guid Id) : ICommand<RestoreUserCommand>;

internal sealed class RestoreUserCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RestoreUserCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreUserCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);
        user.Restore(principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
[DirectoryOwned("A user's roles", OnlyWhenRolesAreBound = true)]
public sealed record AssignRoleToUserCommand(Guid Id, Guid RoleId)
    : ICommand<AssignRoleToUserCommand>;

internal sealed class AssignRoleToUserCommandHandler(
    IUserRepository repository,
    IRoleRepository roles,
    ICurrentPrincipal principal) : IRequestHandler<AssignRoleToUserCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AssignRoleToUserCommand request, CancellationToken cancellationToken)
    {
        // Roles already loaded on the user, so re-assigning an existing role is a no-op rather than
        // a duplicate row.
        var user = await repository.GetWithRolesAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(UserHandlers.EntityType, request.Id);
        var role = await roles.GetAsync(request.RoleId, cancellationToken)
            ?? throw new NotFoundException("Role", request.RoleId);

        user.AssignRole(role, principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationUsersManage)]
[DirectoryOwned("A user's roles", OnlyWhenRolesAreBound = true)]
public sealed record RemoveRoleFromUserCommand(Guid Id, Guid RoleId)
    : ICommand<RemoveRoleFromUserCommand>;

internal sealed class RemoveRoleFromUserCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RemoveRoleFromUserCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveRoleFromUserCommand request, CancellationToken cancellationToken)
    {
        var user = await repository.GetWithRolesAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(UserHandlers.EntityType, request.Id);

        user.RemoveRole(request.RoleId, principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}

/// <summary>
/// The Identity sync reports that it carried the person to Identity as they were at
/// <paramref name="ConcurrencyToken"/>.
/// </summary>
/// <remarks>
/// Only machines send it. It needs the permission that writes sign-in accounts, like the service account's
/// confirmation. The caller is the sync that pushed the change, and nothing else can say what Identity holds. It is
/// idempotent by state: the aggregate ignores a token older than the change, and a wait that is already cleared
/// (ADR008).
/// </remarks>
[RequiresPermission(InternalPermissionNames.Directory.Accounts)]
public sealed record ConfirmUserAccessSyncedCommand(Guid Id, long ConcurrencyToken) : ICommand<ConfirmUserAccessSyncedCommand>;

internal sealed class ConfirmUserAccessSyncedCommandHandler(
    IUserRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ConfirmUserAccessSyncedCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ConfirmUserAccessSyncedCommand request, CancellationToken cancellationToken)
    {
        var user = await UserHandlers.LoadAsync(repository, request.Id, cancellationToken);

        user.ConfirmIdentitySynced(request.ConcurrencyToken, principal.PrincipalId);
        repository.Update(user);
        return user.Id;
    }
}
