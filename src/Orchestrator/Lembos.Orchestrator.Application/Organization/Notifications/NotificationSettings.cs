using DispatchR.Abstractions.Send;
using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Organization.Notifications;

/// <summary>
/// The channels this installation can send through besides the inbox. The Settings tab offers these channels, and a
/// destination may be added only for one of them (ADR019).
/// </summary>
/// <remarks>
/// The answer depends on the installation, not on the reader. Email is offered when the platform has a mail relay to
/// send through. Slack is offered when the installation names the Slack app that posts, and Teams when it names the
/// bot.
/// </remarks>
public interface INotificationChannelResolver
{
    IReadOnlyList<NotificationChannel> Offered { get; }
}

/// <summary>
/// Slack, as the installation's app sees it. It says whether a channel or a person exists there to post to (ADR019).
/// </summary>
public interface ISlackWorkspaceReader
{
    /// <summary>The name of <paramref name="id"/> in the workspace: a channel's name or a person's name.</summary>
    /// <param name="owner">
    /// Whose destination it would be. For a person the id is a member id, and for a group it is a channel id.
    /// </param>
    /// <exception cref="OrchestratorDomainException">
    /// When the app sees no such channel or person. The message says what to do: invite the app, or check the id.
    /// </exception>
    Task<string> NameOfAsync(DestinationOwner owner, string id, CancellationToken ct = default);
}

/// <summary>
/// A person as Microsoft Entra knows them: the object id that the Teams bot uses to open a chat with them, and their
/// name.
/// </summary>
public sealed record TeamsPerson(string ObjectId, string DisplayName);

/// <summary>
/// Teams, as the installation's bot sees it. It says whether a person or a channel exists there to post to (ADR019).
/// </summary>
public interface ITeamsDirectoryReader
{
    /// <summary>
    /// The person that Entra knows by <paramref name="email"/>. The email is their address in Entra, or the name they
    /// sign in with.
    /// </summary>
    /// <exception cref="OrchestratorDomainException">
    /// When Entra has nobody with that email, or the bot's app may not look people up. The message says what to do.
    /// </exception>
    Task<TeamsPerson> PersonAsync(string email, CancellationToken ct = default);

    /// <summary>
    /// The name of the channel that <paramref name="link"/> names: the team's name and the channel's name, for example
    /// <c>Platform › Alerts</c>.
    /// </summary>
    /// <exception cref="OrchestratorDomainException">
    /// When the bot could not post there, for example in a team it was not added to, in a private channel, or in
    /// another organisation's channel. The message says what to do.
    /// </exception>
    Task<string> ChannelAsync(TeamsChannelLink link, CancellationToken ct = default);
}

// ── Read models ──

/// <summary>Somewhere notifications are sent besides the inbox.</summary>
/// <param name="Channel">
/// The <c>NotificationChannel</c> that its address is on: <c>Email</c>, <c>Slack</c> or <c>Teams</c>.
/// </param>
/// <param name="Address">Where it goes. A caller reads it with one fragment per type of address.</param>
/// <param name="Topics">Each a <c>NotificationTopic</c> sent there.</param>
/// <param name="Connection">
/// A <c>DestinationConnection</c>: <c>Pending</c> until its code is entered, then <c>Connected</c>.
/// </param>
/// <param name="CodeExpiresAt">For a pending destination, when the code last sent to it stops working.</param>
public sealed record NotificationDestinationModel(
    Guid Id,
    string Channel,
    NotificationAddressModel Address,
    IReadOnlyList<string> Topics,
    bool IncludeSubgroups,
    bool IsPaused,
    string Connection,
    DateTimeOffset? ConnectedAt,
    DateTimeOffset? CodeExpiresAt);

/// <summary>What one of the reader's own channels carries, and where it goes.</summary>
/// <param name="Channel">A <c>NotificationChannel</c>: <c>Email</c>, <c>Slack</c> or <c>Teams</c>.</param>
/// <param name="Topics">Each a <c>NotificationTopic</c> sent there.</param>
/// <param name="IsDefault">
/// True while the reader has never chosen topics. Then <paramref name="Topics"/> are the platform's default: what waits
/// for their decision.
/// </param>
/// <param name="Address">
/// Where it goes: their account's email, or the Slack or Teams address they gave. Null while that channel waits for an
/// address.
/// </param>
/// <param name="Connection">
/// <c>Connected</c>, which email always is, because its address is the account's. <c>Pending</c> until the code sent
/// there is entered. <c>None</c> while the channel waits for its address.
/// </param>
/// <param name="CodeExpiresAt">For a pending channel, when the code last sent to it stops working.</param>
public sealed record PersonalChannelModel(
    string Channel,
    IReadOnlyList<string> Topics,
    bool IsDefault,
    NotificationAddressModel? Address = null,
    string Connection = PersonalChannelModel.Connected,
    DateTimeOffset? CodeExpiresAt = null)
{
    public const string Connected = nameof(DestinationConnection.Connected);

    /// <summary>A channel that waits for the reader's address before anything can be sent there.</summary>
    public const string None = nameof(None);
}

/// <summary>One of the reader's groups, where its notifications go, and whether the reader may change that.</summary>
/// <param name="CanChange">
/// Whether the reader may add, change or remove the group's destinations, which is whether they may change the group.
/// </param>
/// <param name="Ancestors">
/// The groups it is in, outermost first. A notification goes up through these groups from it. They also tell apart two
/// groups whose names are alike.
/// </param>
public sealed record GroupNotificationSettingsModel(
    Guid GroupId,
    string GroupName,
    bool CanChange,
    IReadOnlyList<NotificationDestinationModel> Destinations,
    IReadOnlyList<string> Ancestors);

/// <summary>Where the reader's notifications go, and their groups'.</summary>
/// <param name="Channels">Each a <c>NotificationChannel</c> this installation offers.</param>
/// <param name="Personal">Each offered channel as it reaches the reader: their own choice, or the default.</param>
/// <param name="Groups">Every group the reader is a member of, with its destinations.</param>
public sealed record NotificationSettingsModel(
    IReadOnlyList<string> Channels,
    IReadOnlyList<PersonalChannelModel> Personal,
    IReadOnlyList<GroupNotificationSettingsModel> Groups);

public interface INotificationSettingsReadStore
{
    /// <summary><paramref name="userId"/>'s own destinations, and their account's email as it is now.</summary>
    Task<(string? AccountEmail, IReadOnlyList<NotificationDestinationModel> Destinations)> OwnAsync(
        Guid userId,
        CancellationToken ct = default);

    /// <summary>
    /// The groups that <paramref name="userId"/> is a member of, ordered by name. Each comes with the groups it is in,
    /// outermost first, and with its destinations.
    /// </summary>
    Task<IReadOnlyList<(Guid GroupId, string GroupName, IReadOnlyList<string> Ancestors, IReadOnlyList<NotificationDestinationModel> Destinations)>> GroupsOfAsync(
        Guid userId,
        CancellationToken ct = default);
}

/// <summary>Where the caller's notifications go, and their groups'.</summary>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record GetMyNotificationSettingsQuery : IQuery<GetMyNotificationSettingsQuery, NotificationSettingsModel>;

internal sealed class GetMyNotificationSettingsQueryHandler(
    INotificationSettingsReadStore store,
    INotificationChannelResolver channels,
    ICurrentPrincipal principal) : IRequestHandler<GetMyNotificationSettingsQuery, ValueTask<NotificationSettingsModel>>
{
    public async ValueTask<NotificationSettingsModel> Handle(
        GetMyNotificationSettingsQuery request,
        CancellationToken cancellationToken)
    {
        var userId = principal.RequirePrincipalId();

        // A member reaches their own group, so the permission is the whole question.
        var canChange = principal.HasPermission(Permission.OrganizationGroupsWrite);
        var (accountEmail, own) = await store.OwnAsync(userId, cancellationToken);

        return new NotificationSettingsModel(
            [.. channels.Offered.Select(channel => channel.ToString())],
            [
                .. channels.Offered.Select(channel =>
                    own.FirstOrDefault(destination => destination.Channel == channel.ToString()) is { } chosen
                        ? new PersonalChannelModel(
                            chosen.Channel, chosen.Topics, IsDefault: false, chosen.Address, chosen.Connection,
                            chosen.CodeExpiresAt)
                        : NotificationSettingsHandlers.NeedsAddress(channel)
                            ? new PersonalChannelModel(
                                channel.ToString(), DefaultTopics, IsDefault: true, Connection: PersonalChannelModel.None)
                            : new PersonalChannelModel(
                                channel.ToString(), DefaultTopics, IsDefault: true, new AccountEmailAddressModel(accountEmail)))
            ],
            [
                .. (await store.GroupsOfAsync(userId, cancellationToken))
                    .Select(group => new GroupNotificationSettingsModel(
                        group.GroupId, group.GroupName, canChange, group.Destinations, group.Ancestors))
            ]);
    }

    private static IReadOnlyList<string> DefaultTopics =>
        [.. NotificationDestination.DefaultPersonalTopics.Select(topic => topic.ToString())];
}

// ── The reader's own ──

/// <summary>
/// Sets which topics the caller's own <paramref name="Channel"/> carries. The first time, this turns the channel on for
/// them, but Slack and Teams need an address first. An empty list sends them nothing there.
/// </summary>
/// <param name="Channel">A <c>NotificationChannel</c> this installation offers.</param>
/// <param name="Topics">Each a <c>NotificationTopic</c>.</param>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record SetMyNotificationTopicsCommand(string Channel, IReadOnlyList<string> Topics)
    : ICommand<SetMyNotificationTopicsCommand>;

internal sealed class SetMyNotificationTopicsCommandHandler(
    INotificationDestinationRepository repository,
    INotificationChannelResolver channels,
    ICurrentPrincipal principal) : IRequestHandler<SetMyNotificationTopicsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetMyNotificationTopicsCommand request, CancellationToken cancellationToken)
    {
        var userId = principal.RequirePrincipalId();
        var channel = NotificationSettingsHandlers.Offered(channels, request.Channel);
        var topics = NotificationSettingsHandlers.Topics(request.Topics);

        var own = await NotificationSettingsHandlers.OwnAsync(repository, userId, channel, cancellationToken);

        if (own is null && NotificationSettingsHandlers.NeedsAddress(channel))
        {
            throw new OrchestratorDomainException(
                $"Give your {channel} address first: nothing is sent there until you have entered the code sent to it.");
        }

        if (own is null)
        {
            own = NotificationDestination.PersonalEmail(userId, topics, userId);
            repository.Add(own);
        }
        else
        {
            own.ReplaceTopics(topics, userId);
        }

        return own.Id;
    }
}

/// <summary>
/// Sets where the caller's own Slack or Teams notifications go: their Slack member id, or the email that Entra knows
/// them by. It replaces any address given before on that channel. Nothing is sent there until they enter the code sent
/// to it, so nobody gets another person's messages.
/// </summary>
/// <param name="Address">
/// Exactly one member is set, and its name says the type. The channel must be one that this installation offers.
/// </param>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record SetMyNotificationAddressCommand(PersonalNotificationAddressInput Address)
    : ICommand<SetMyNotificationAddressCommand>;

internal sealed class SetMyNotificationAddressCommandHandler(
    INotificationDestinationRepository repository,
    INotificationChannelResolver channels,
    ISlackWorkspaceReader slack,
    ITeamsDirectoryReader teams,
    ICurrentPrincipal principal) : IRequestHandler<SetMyNotificationAddressCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetMyNotificationAddressCommand request, CancellationToken cancellationToken)
    {
        var userId = principal.RequirePrincipalId();
        var channel = NotificationSettingsHandlers.Offered(
            channels, NotificationAddressMapping.ChannelOf(request.Address));

        // A person's Teams is opened by their Entra object id, which nobody knows by heart: they give the email Entra
        // knows them by, and Entra is asked whose it is before anything else.
        var person = request.Address.TeamsUser is { } teamsUser
            ? await teams.PersonAsync(EmailAddress.Normalize(teamsUser.Email), cancellationToken)
            : null;
        NotificationAddress address = person is not null
            ? new TeamsUserAddress(person.ObjectId, person.DisplayName)
            : new SlackMemberAddress(request.Address.SlackMember!.MemberId);

        var own = await NotificationSettingsHandlers.OwnAsync(repository, userId, channel, cancellationToken);

        // The same address again is a code asked for again, not a new destination: what it carries is kept.
        if (own is not null && own.Address.IsSamePlaceAs(address))
        {
            if (!own.IsConnected)
                own.RequestCode(userId);

            return own.Id;
        }

        // Asked of Slack only for a new address, so a member id mistyped is refused here rather than as a code that never
        // arrives; their name is kept for the page to show.
        if (address is SlackMemberAddress member)
        {
            var name = await slack.NameOfAsync(DestinationOwner.Person, member.MemberId, cancellationToken);
            address = new SlackMemberAddress(member.MemberId, name);
        }

        var topics = own?.Topics.ToList() ?? [.. NotificationDestination.DefaultPersonalTopics];

        if (own is not null)
        {
            own.Remove(userId);
            repository.Remove(own);
        }

        var added = NotificationDestination.ForPerson(userId, address, topics, userId);
        repository.Add(added);
        return added.Id;
    }
}

/// <summary>Connects the caller's own <paramref name="Channel"/> with the code sent there.</summary>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record ConnectMyNotificationChannelCommand(string Channel, string Code) : ICommand<ConnectMyNotificationChannelCommand>;

internal sealed class ConnectMyNotificationChannelCommandHandler(
    INotificationDestinationRepository repository,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<ConnectMyNotificationChannelCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ConnectMyNotificationChannelCommand request, CancellationToken cancellationToken)
    {
        var userId = principal.RequirePrincipalId();
        var own = await NotificationSettingsHandlers.RequireOwnAsync(repository, userId, request.Channel, cancellationToken);

        own.Connect(request.Code, clock.GetUtcNow(), userId);
        return own.Id;
    }
}

/// <summary>Sends the caller's own pending channel another code — for one that expired, or never arrived.</summary>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record RequestMyNotificationCodeCommand(string Channel) : ICommand<RequestMyNotificationCodeCommand>;

internal sealed class RequestMyNotificationCodeCommandHandler(
    INotificationDestinationRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RequestMyNotificationCodeCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RequestMyNotificationCodeCommand request, CancellationToken cancellationToken)
    {
        var userId = principal.RequirePrincipalId();
        var own = await NotificationSettingsHandlers.RequireOwnAsync(repository, userId, request.Channel, cancellationToken);

        own.RequestCode(userId);
        return own.Id;
    }
}

/// <summary>
/// Stops the caller's own <paramref name="Channel"/>, their Slack or their Teams, and forgets the address it sent to.
/// </summary>
/// <remarks>Not for email, which uses the account's address. To turn email off, choose no topics.</remarks>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record RemoveMyNotificationChannelCommand(string Channel) : ICommand<RemoveMyNotificationChannelCommand>;

internal sealed class RemoveMyNotificationChannelCommandHandler(
    INotificationDestinationRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RemoveMyNotificationChannelCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveMyNotificationChannelCommand request, CancellationToken cancellationToken)
    {
        var userId = principal.RequirePrincipalId();
        var own = await NotificationSettingsHandlers.RequireOwnAsync(repository, userId, request.Channel, cancellationToken);

        own.Remove(userId);
        repository.Remove(own);
        return own.Id;
    }
}

// ── A group's ──

/// <summary>
/// Adds somewhere a group's notifications go. It waits, sending nothing, until the code sent to it is entered.
/// </summary>
/// <param name="Address">
/// Exactly one member is set, and its name says the type: an email address, a Slack channel's id, or a Teams channel's
/// link. The channel must be one that this installation offers.
/// </param>
/// <param name="Topics">Each a <c>NotificationTopic</c>.</param>
/// <param name="IncludeSubgroups">Whether notifications about what the group's subgroups own also go to it.</param>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record AddGroupNotificationDestinationCommand(
    Guid GroupId,
    GroupNotificationAddressInput Address,
    IReadOnlyList<string> Topics,
    bool IncludeSubgroups = true) : ICommand<AddGroupNotificationDestinationCommand>;

internal sealed class AddGroupNotificationDestinationCommandHandler(
    INotificationDestinationRepository repository,
    IGroupReader groups,
    INotificationChannelResolver channels,
    ISlackWorkspaceReader slack,
    ITeamsDirectoryReader teams,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<AddGroupNotificationDestinationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AddGroupNotificationDestinationCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var group = await groups.GetAsync(request.GroupId, cancellationToken)
                    ?? throw new NotFoundException("Group", request.GroupId);
        await ownership.EnsureReachesAsync(group.Id, group.Name, cancellationToken);

        NotificationSettingsHandlers.Offered(channels, NotificationAddressMapping.ChannelOf(request.Address));

        var address = await NotificationAddressMapping.ToAddressAsync(request.Address, slack, teams, cancellationToken);
        var destination = NotificationDestination.ForGroup(
            group.Id, address, NotificationSettingsHandlers.Topics(request.Topics), request.IncludeSubgroups, actorId);

        if ((await repository.GetForOwnersAsync(DestinationOwner.Group, [group.Id], cancellationToken))
            .Any(existing => existing.Address.IsSamePlaceAs(address)))
        {
            throw new OrchestratorDomainException($"{group.Name} already sends to {Shown(address)}.");
        }

        repository.Add(destination);
        return destination.Id;
    }

    private static string? Shown(NotificationAddress address) => address switch
    {
        SlackChannelAddress { Name: { } name } => name,
        TeamsChannelAddress { Name: { } name } => name,
        _ => address.To
    };
}

/// <summary>
/// Sets which topics a group's destination carries, whether it covers subgroups, and whether it is paused.
/// </summary>
/// <param name="Topics">Each a <c>NotificationTopic</c>.</param>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record UpdateGroupNotificationDestinationCommand(
    Guid Id,
    IReadOnlyList<string> Topics,
    bool IncludeSubgroups,
    bool Paused) : ICommand<UpdateGroupNotificationDestinationCommand>;

internal sealed class UpdateGroupNotificationDestinationCommandHandler(
    INotificationDestinationRepository repository,
    IGroupReader groups,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<UpdateGroupNotificationDestinationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateGroupNotificationDestinationCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var destination = await NotificationSettingsHandlers.LoadGroupsAsync(repository, groups, ownership, request.Id, cancellationToken);

        destination.ReplaceTopics(NotificationSettingsHandlers.Topics(request.Topics), actorId);
        destination.ChangeSubgroups(request.IncludeSubgroups, actorId);

        if (request.Paused)
            destination.Pause(actorId);
        else
            destination.Resume(actorId);

        return destination.Id;
    }
}

/// <summary>Stops a group's notifications going to one of its destinations.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record RemoveGroupNotificationDestinationCommand(Guid Id) : ICommand<RemoveGroupNotificationDestinationCommand>;

internal sealed class RemoveGroupNotificationDestinationCommandHandler(
    INotificationDestinationRepository repository,
    IGroupReader groups,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<RemoveGroupNotificationDestinationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveGroupNotificationDestinationCommand request, CancellationToken cancellationToken)
    {
        var destination = await NotificationSettingsHandlers.LoadGroupsAsync(repository, groups, ownership, request.Id, cancellationToken);

        destination.Remove(principal.RequirePrincipalId());
        repository.Remove(destination);
        return destination.Id;
    }
}

/// <summary>Sends a group's pending destination another code — for one that expired, or never arrived.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record RequestNotificationDestinationCodeCommand(Guid Id) : ICommand<RequestNotificationDestinationCodeCommand>;

internal sealed class RequestNotificationDestinationCodeCommandHandler(
    INotificationDestinationRepository repository,
    IGroupReader groups,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<RequestNotificationDestinationCodeCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RequestNotificationDestinationCodeCommand request, CancellationToken cancellationToken)
    {
        var destination = await NotificationSettingsHandlers.LoadGroupsAsync(repository, groups, ownership, request.Id, cancellationToken);

        destination.RequestCode(principal.RequirePrincipalId());
        return destination.Id;
    }
}

/// <summary>Connects a group's destination with the code sent to it, after which notifications go there.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record ConnectNotificationDestinationCommand(Guid Id, string Code) : ICommand<ConnectNotificationDestinationCommand>;

internal sealed class ConnectNotificationDestinationCommandHandler(
    INotificationDestinationRepository repository,
    IGroupReader groups,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<ConnectNotificationDestinationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ConnectNotificationDestinationCommand request, CancellationToken cancellationToken)
    {
        var destination = await NotificationSettingsHandlers.LoadGroupsAsync(repository, groups, ownership, request.Id, cancellationToken);

        destination.Connect(request.Code, clock.GetUtcNow(), principal.RequirePrincipalId());
        return destination.Id;
    }
}

internal static class NotificationSettingsHandlers
{
    internal static NotificationChannel Offered(INotificationChannelResolver channels, string requested) =>
        Offered(channels, RequestMapping.ToEnum<NotificationChannel>(requested, "channel"));

    internal static NotificationChannel Offered(INotificationChannelResolver channels, NotificationChannel channel) =>
        channels.Offered.Contains(channel)
            ? channel
            : throw new OrchestratorDomainException(
                $"{channel} is not set up on this installation, so nothing can be sent that way. It needs "
                + channel switch
                {
                    NotificationChannel.Slack => "the installation's Slack app",
                    NotificationChannel.Teams => "the installation's Teams bot",
                    _ => "its relay"
                }
                + " configured first.");

    /// <summary>
    /// Whether a person gives the address themselves, because the platform does not know it. This is true for their
    /// Slack or Teams, and false for their email.
    /// </summary>
    internal static bool NeedsAddress(NotificationChannel channel) => channel != NotificationChannel.Email;

    /// <summary>The caller's own destination on <paramref name="channel"/>, if they have one.</summary>
    internal static async Task<NotificationDestination?> OwnAsync(
        INotificationDestinationRepository repository,
        Guid userId,
        NotificationChannel channel,
        CancellationToken ct) =>
        (await repository.GetForOwnersAsync(DestinationOwner.Person, [userId], ct))
            .FirstOrDefault(destination => destination.Channel == channel);

    internal static async Task<NotificationDestination> RequireOwnAsync(
        INotificationDestinationRepository repository,
        Guid userId,
        string requested,
        CancellationToken ct)
    {
        var channel = RequestMapping.ToEnum<NotificationChannel>(requested, "channel");

        if (!NeedsAddress(channel))
            throw new OrchestratorDomainException($"Your {channel} is your account's: it needs no code, and its topics turn it off.");

        return await OwnAsync(repository, userId, channel, ct)
               ?? throw new OrchestratorDomainException($"You have not given {Article.Before(channel)} address yet.");
    }

    internal static IReadOnlyList<NotificationTopic> Topics(IReadOnlyList<string> topics) =>
        [.. topics.Select(topic => RequestMapping.ToEnum<NotificationTopic>(topic, "topics")).Distinct()];

    /// <summary>A group's destination. It is returned only after the check that the caller reaches the group.</summary>
    internal static async Task<NotificationDestination> LoadGroupsAsync(
        INotificationDestinationRepository repository,
        IGroupReader groups,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct)
    {
        var destination = await repository.GetAsync(id, ct);

        if (destination is not { OwnerType: DestinationOwner.Group })
            throw new NotFoundException("NotificationDestination", id);

        var group = await groups.GetAsync(destination.OwnerId, ct) ?? throw new NotFoundException("Group", destination.OwnerId);
        await ownership.EnsureReachesAsync(group.Id, group.Name, ct);
        return destination;
    }
}
