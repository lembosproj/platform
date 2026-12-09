using System.Text.RegularExpressions;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// Where a destination sends. There is one record per type, each with only what its type has (ADR003, ADR019).
/// </summary>
/// <remarks>
/// One record per type, rather than one address read by owner and channel, because an id means something different
/// for each type. Each type checks its own address and says its channel and who can own it.
/// </remarks>
public abstract record NotificationAddress : PolymorphicValueObject<NotificationAddressType>
{
    /// <summary>The longest address kept: an email address's limit, longer than any chat id.</summary>
    public const int MaxLength = 320;

    public const int NameMaxLength = 256;

    public abstract NotificationChannel Channel { get; }

    /// <summary>Who can own a destination with this address: a person or a group.</summary>
    public abstract DestinationOwner Owner { get; }

    /// <summary>
    /// Where it goes, as the channel writes it: an email address, a Slack id, an Entra object id or a Teams channel's
    /// id. Null for an account's email, which is the account's address at the time a message is sent.
    /// </summary>
    public abstract string? To { get; }

    /// <summary>
    /// Whether <paramref name="other"/> goes to the same place. A chat address's name is left out: it is what the place
    /// was called when added, and a channel renamed since is still the same channel.
    /// </summary>
    public bool IsSamePlaceAs(NotificationAddress other) => Type == other.Type && To == other.To;

    private protected static string Given(string? value, string what)
    {
        var trimmed = value?.Trim() ?? string.Empty;

        return trimmed.Length is 0 or > MaxLength
            ? throw new OrchestratorDomainException($"{what} is 1 to {MaxLength} characters.")
            : trimmed;
    }

    /// <summary>The name of a chat address in its channel when it was added. Null when no name was given.</summary>
    private protected static string? NameOf(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null
        : name.Trim() is var named && named.Length > NameMaxLength ? named[..NameMaxLength]
        : named;
}

/// <summary>
/// A person's own email: their account's address at the time a message is sent, which Identity has proved. It is
/// connected at once.
/// </summary>
public sealed record AccountEmailAddress : NotificationAddress
{
    public override NotificationAddressType Type => NotificationAddressType.AccountEmail;

    public override NotificationChannel Channel => NotificationChannel.Email;

    public override DestinationOwner Owner => DestinationOwner.Person;

    public override string? To => null;
}

/// <summary>An email address a group gave, kept in lower case.</summary>
public sealed record EmailAddress : NotificationAddress
{
    public EmailAddress(string email) => Email = Normalize(email);

    public string Email { get; }

    public override NotificationAddressType Type => NotificationAddressType.Email;

    public override NotificationChannel Channel => NotificationChannel.Email;

    public override DestinationOwner Owner => DestinationOwner.Group;

    public override string To => Email;

    /// <summary>Trims an email address and puts it in lower case. Throws when it is not an email address.</summary>
    /// <remarks>Also how a person's Teams is looked up, by the email Entra knows them by.</remarks>
    public static string Normalize(string email)
    {
        var given = Given(email, "An email address");

        return given.Count(character => character == '@') == 1
               && given.IndexOf('@') is > 0 and var at && at < given.Length - 1
               && !given.Any(char.IsWhiteSpace)
            ? given.ToLowerInvariant()
            : throw new OrchestratorDomainException($"'{given}' is not an email address.");
    }
}

/// <summary>A person in Slack, by member id. The installation's app writes to them as a direct message.</summary>
public sealed record SlackMemberAddress : NotificationAddress
{
    /// <param name="name">Their name in Slack when it was given, for a page to show rather than an id.</param>
    public SlackMemberAddress(string memberId, string? name = null)
    {
        MemberId = SlackIds.Of(memberId, "UW") ?? throw new OrchestratorDomainException(
            $"'{memberId?.Trim()}' is not a Slack member id. It starts with U, and is on your Slack profile under ⋮, "
            + "Copy member ID.");
        Name = NameOf(name);
    }

    /// <summary>A member id as Slack's pages copy it: U…, or W… in an Enterprise Grid.</summary>
    public string MemberId { get; }

    public string? Name { get; }

    public override NotificationAddressType Type => NotificationAddressType.SlackMember;

    public override NotificationChannel Channel => NotificationChannel.Slack;

    public override DestinationOwner Owner => DestinationOwner.Person;

    public override string To => MemberId;
}

/// <summary>A Slack channel a group gave, by its id, posted in by the installation's app.</summary>
public sealed record SlackChannelAddress : NotificationAddress
{
    /// <param name="name">Its name in Slack when it was added — <c>#platform-alerts</c>.</param>
    public SlackChannelAddress(string channelId, string? name = null)
    {
        ChannelId = SlackIds.Of(channelId, "CG") ?? throw new OrchestratorDomainException(
            $"'{channelId?.Trim()}' is not a Slack channel id. It starts with C, and is at the bottom of the channel's "
            + "details.");
        Name = NameOf(name);
    }

    /// <summary>A channel's id as Slack's pages copy it: C…, or G… for an older private one.</summary>
    public string ChannelId { get; }

    public string? Name { get; }

    public override NotificationAddressType Type => NotificationAddressType.SlackChannel;

    public override NotificationChannel Channel => NotificationChannel.Slack;

    public override DestinationOwner Owner => DestinationOwner.Group;

    public override string To => ChannelId;
}

/// <summary>A person in Teams, by their Microsoft Entra object id, written to in their chat with the bot.</summary>
public sealed record TeamsUserAddress : NotificationAddress
{
    /// <param name="name">Their name in Entra, for a page to show rather than an id.</param>
    public TeamsUserAddress(string objectId, string? name = null)
    {
        ObjectId = Guid.TryParse(objectId?.Trim(), out var id)
            ? id.ToString()
            : throw new OrchestratorDomainException(
                $"'{objectId?.Trim()}' is not a Microsoft Entra object id. A person's Teams is found by their email "
                + "address.");
        Name = NameOf(name);
    }

    /// <summary>What the bot opens a chat with them by. Never typed in: Entra is asked for it by their email.</summary>
    public string ObjectId { get; }

    public string? Name { get; }

    public override NotificationAddressType Type => NotificationAddressType.TeamsUser;

    public override NotificationChannel Channel => NotificationChannel.Teams;

    public override DestinationOwner Owner => DestinationOwner.Person;

    public override string To => ObjectId;
}

/// <summary>A Teams channel a group gave, by its thread id, where the bot starts a new post.</summary>
public sealed partial record TeamsChannelAddress : NotificationAddress
{
    /// <param name="name">Its team's name and its own when it was added — <c>Platform › Alerts</c>.</param>
    public TeamsChannelAddress(string channelId, string? name = null)
    {
        var given = Given(channelId, "A Teams channel's id");

        ChannelId = ThreadId().IsMatch(given)
            ? given
            : throw new OrchestratorDomainException(
                $"'{given}' is not a Teams channel id. A channel is found by its link: ⋯ beside its name, then Get "
                + "link to channel.");
        Name = NameOf(name);
    }

    /// <summary>The channel's thread id, <c>19:…@thread.tacv2</c>, as Teams writes it. Read from its link.</summary>
    public string ChannelId { get; }

    public string? Name { get; }

    public override NotificationAddressType Type => NotificationAddressType.TeamsChannel;

    public override NotificationChannel Channel => NotificationChannel.Teams;

    public override DestinationOwner Owner => DestinationOwner.Group;

    public override string To => ChannelId;

    [GeneratedRegex(@"^19:[^\s@/]+@thread\.(tacv2|skype)$")]
    private static partial Regex ThreadId();
}

/// <summary>
/// Slack's ids as its pages copy them: letters and digits, starting with the letter of what they name. Never a name,
/// because a renamed place would no longer be found.
/// </summary>
internal static class SlackIds
{
    public static string? Of(string? value, string firsts)
    {
        var upper = value?.Trim().ToUpperInvariant() ?? string.Empty;

        return upper.Length is >= 3 and <= 24 && firsts.Contains(upper[0]) && upper.All(char.IsAsciiLetterOrDigit)
            ? upper
            : null;
    }
}
