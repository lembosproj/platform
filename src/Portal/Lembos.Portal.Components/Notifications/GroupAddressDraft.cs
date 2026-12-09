using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Notifications.Dialogs;
using Lembos.Portal.Components.Shared.Notifications;

namespace Lembos.Portal.Components.Notifications;

/// <summary>
/// A group's address while it is written in its sheet. It is then sent as its type's member of the address input.
/// There is one class per type of address a group can have, and that type's fields component edits it.
/// </summary>
public abstract class GroupAddressDraft
{
    /// <summary>
    /// Its type. This is also the member of the address input that it is sent as, and the name the server keys its
    /// errors under.
    /// </summary>
    public abstract string Type { get; }

    public abstract GroupNotificationAddressInput ToInput();

    /// <summary>A value as it is sent: trimmed, and empty when left empty, so the server's refusal names it.</summary>
    protected static string Given(string? value) => value?.Trim() ?? string.Empty;
}

public sealed class EmailAddressDraft : GroupAddressDraft
{
    public override string Type => "Email";

    public string? Email { get; set; }

    public override GroupNotificationAddressInput ToInput() => new() { Email = new EmailAddressInput { Email = Given(Email) } };
}

public sealed class SlackChannelAddressDraft : GroupAddressDraft
{
    public override string Type => "SlackChannel";

    public string? ChannelId { get; set; }

    public override GroupNotificationAddressInput ToInput() =>
        new() { SlackChannel = new SlackChannelAddressInput { ChannelId = Given(ChannelId) } };
}

public sealed class TeamsChannelAddressDraft : GroupAddressDraft
{
    public override string Type => "TeamsChannel";

    /// <summary>The channel's link, which names its team and tenant as well as the channel.</summary>
    public string? Link { get; set; }

    public override GroupNotificationAddressInput ToInput() =>
        new() { TeamsChannel = new TeamsChannelAddressInput { Link = Given(Link) } };
}

/// <summary>
/// What the Portal needs for one type of group address: the channel it is on, its draft, its fields, and what happens
/// after it is added.
/// </summary>
/// <param name="Description">What adding one starts, as its sheet shows it.</param>
internal sealed record GroupAddressTypeDescriptor(
    string Channel,
    Func<GroupAddressDraft> NewDraft,
    Type Fields,
    string Description);

/// <summary>The types of address a group can give, one per channel, found by the channel its button names.</summary>
internal static class GroupAddressTypes
{
    public static IReadOnlyList<GroupAddressTypeDescriptor> All { get; } =
    [
        new(NotificationChannels.Email, () => new EmailAddressDraft(), typeof(EmailAddressFields),
            "A code is sent to the address. Nothing else goes there until somebody enters it here."),
        new(NotificationChannels.Slack, () => new SlackChannelAddressDraft(), typeof(SlackChannelAddressFields),
            "The Lembos app posts a code in the channel. Nothing else goes there until somebody enters it here."),
        new(NotificationChannels.Teams, () => new TeamsChannelAddressDraft(), typeof(TeamsChannelAddressFields),
            "The Lembos app posts a code in the channel, as a new post. Nothing else goes there until somebody enters it "
            + "here.")
    ];

    public static GroupAddressTypeDescriptor Of(string channel) =>
        All.FirstOrDefault(type => type.Channel == channel) ?? All[0];
}
