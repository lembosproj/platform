using Lembos.Core;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Organization.Notifications;

// ── Read models ──

/// <summary>
/// Where a destination sends to. A caller reads it with one fragment per type. A person's address is their account
/// email, Slack or Teams. A group's address is an email address, a Slack channel or a Teams channel.
/// </summary>
/// <param name="Type">A <c>NotificationAddressType</c>, which says the channel and whose it is.</param>
public abstract record NotificationAddressModel(string Type);

/// <param name="Address">
/// The account's email address as it is now. It is null once the account is no longer active.
/// </param>
public sealed record AccountEmailAddressModel(string? Address)
    : NotificationAddressModel(nameof(NotificationAddressType.AccountEmail));

public sealed record EmailAddressModel(string Email) : NotificationAddressModel(nameof(NotificationAddressType.Email));

/// <param name="Name">Their name in Slack, if it was given. It is shown in place of the id.</param>
public sealed record SlackMemberAddressModel(string MemberId, string? Name)
    : NotificationAddressModel(nameof(NotificationAddressType.SlackMember));

/// <param name="Name">The channel's name when it was added, for example <c>#platform-alerts</c>.</param>
public sealed record SlackChannelAddressModel(string ChannelId, string? Name)
    : NotificationAddressModel(nameof(NotificationAddressType.SlackChannel));

/// <param name="ObjectId">Their Microsoft Entra object id. The bot uses it to open a chat with them.</param>
/// <param name="Name">Their name in Entra.</param>
public sealed record TeamsUserAddressModel(string ObjectId, string? Name)
    : NotificationAddressModel(nameof(NotificationAddressType.TeamsUser));

/// <param name="ChannelId">The channel's thread id, <c>19:…@thread.tacv2</c>.</param>
/// <param name="Name">
/// The team's name and the channel's name when it was added, for example <c>Platform › Alerts</c>.
/// </param>
public sealed record TeamsChannelAddressModel(string ChannelId, string? Name)
    : NotificationAddressModel(nameof(NotificationAddressType.TeamsChannel));

// ── Inputs ──
//
// An address on the way in: an object with exactly one member set, named for its type, and only the types its owner can
// have — `{ slackChannel: { channelId } }` for a group, `{ slackMember: { memberId } }` for the caller. The schema says
// so with @oneOf, configured in the GraphQL project because this layer references no transport; the mapping below
// refuses any other count as well.

/// <summary>Where a group's notifications go. Exactly one member is set, and its name says the type.</summary>
public sealed record GroupNotificationAddressInput(
    EmailAddressInput? Email = null,
    SlackChannelAddressInput? SlackChannel = null,
    TeamsChannelAddressInput? TeamsChannel = null);

public sealed record EmailAddressInput(string Email);

/// <param name="ChannelId">The id that Slack copies at the bottom of the channel's details. It starts with C.</param>
public sealed record SlackChannelAddressInput(string ChannelId);

/// <param name="Link">
/// The channel's link, from ⋯ beside its name and then Get link to channel. The link names the team and the tenant as
/// well as the channel.
/// </param>
public sealed record TeamsChannelAddressInput(string Link);

/// <summary>The caller's own Slack or Teams address. Exactly one member is set, and its name says the type.</summary>
public sealed record PersonalNotificationAddressInput(
    SlackMemberAddressInput? SlackMember = null,
    TeamsUserAddressInput? TeamsUser = null);

/// <param name="MemberId">
/// The id that Slack copies from their profile, under ⋮ and then Copy member ID. It starts with U.
/// </param>
public sealed record SlackMemberAddressInput(string MemberId);

/// <param name="Email">
/// The email that Microsoft Entra knows them by. Entra is asked for their object id by this email, and the bot uses
/// that id to open a chat with them.
/// </param>
public sealed record TeamsUserAddressInput(string Email);

/// <summary>
/// Maps addresses from the wire into the domain and back. An address on the way in goes through its own constructor,
/// and a Slack or Teams address takes the name that Slack or Teams gives it.
/// </summary>
public static class NotificationAddressMapping
{
    /// <summary>The channel of a group's address. It refuses an input that gives no type or more than one.</summary>
    internal static NotificationChannel ChannelOf(GroupNotificationAddressInput input)
    {
        RequireOne(input.Email, input.SlackChannel, input.TeamsChannel);

        return input.Email is not null ? NotificationChannel.Email
            : input.SlackChannel is not null ? NotificationChannel.Slack
            : NotificationChannel.Teams;
    }

    /// <summary>The channel of the caller's address. It refuses an input that gives no type or more than one.</summary>
    internal static NotificationChannel ChannelOf(PersonalNotificationAddressInput input)
    {
        RequireOne(input.SlackMember, input.TeamsUser);

        return input.SlackMember is not null ? NotificationChannel.Slack : NotificationChannel.Teams;
    }

    /// <summary>
    /// A group's address, with the name it has in Slack or Teams. This method asks Slack or Teams about a channel
    /// first. So a mistyped id, or a channel the app was never invited to, is refused here, and not later as a code
    /// that never arrives.
    /// </summary>
    internal static async Task<NotificationAddress> ToAddressAsync(
        GroupNotificationAddressInput input,
        ISlackWorkspaceReader slack,
        ITeamsDirectoryReader teams,
        CancellationToken ct)
    {
        if (input.Email is { } email)
            return new EmailAddress(email.Email);

        if (input.SlackChannel is { } given)
        {
            var channelId = new SlackChannelAddress(given.ChannelId).ChannelId;
            return new SlackChannelAddress(channelId, await slack.NameOfAsync(DestinationOwner.Group, channelId, ct));
        }

        var link = TeamsChannelLink.Parse(input.TeamsChannel!.Link);
        return new TeamsChannelAddress(link.ChannelId, await teams.ChannelAsync(link, ct));
    }

    public static NotificationAddressModel ToModel(NotificationAddress address, string? accountEmail) => address switch
    {
        AccountEmailAddress => new AccountEmailAddressModel(accountEmail),
        EmailAddress email => new EmailAddressModel(email.Email),
        SlackMemberAddress member => new SlackMemberAddressModel(member.MemberId, member.Name),
        SlackChannelAddress channel => new SlackChannelAddressModel(channel.ChannelId, channel.Name),
        TeamsUserAddress user => new TeamsUserAddressModel(user.ObjectId, user.Name),
        TeamsChannelAddress channel => new TeamsChannelAddressModel(channel.ChannelId, channel.Name),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(address.Type)} address.")
    };

    private static void RequireOne(params object?[] members)
    {
        var given = members.Count(member => member is not null);

        if (given != 1)
        {
            throw new OrchestratorDomainException(
                $"An address is given as one type, and {(given == 0 ? "none was given" : $"{given} were given")}.");
        }
    }
}
