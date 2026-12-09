namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>How a notification reaches somebody beyond their inbox, which every notification reaches.</summary>
public enum NotificationChannel
{
    Email = 1,

    /// <summary>
    /// A Slack channel for a group, or a direct message for a person. The installation's Slack app posts it.
    /// </summary>
    Slack = 2,

    /// <summary>
    /// A Teams channel for a group, or a chat with the bot for a person. The installation's Teams bot posts it.
    /// </summary>
    Teams = 3
}

/// <summary>Who owns a destination: one person, or a group whose team shares it.</summary>
public enum DestinationOwner
{
    Person = 1,
    Group = 2
}

/// <summary>The type of a destination's address: who owns it, and on which channel.</summary>
public enum NotificationAddressType
{
    /// <summary>A person's account email, at the time a message is sent.</summary>
    AccountEmail = 1,

    /// <summary>An email address a group gave.</summary>
    Email = 2,

    /// <summary>A person in Slack, written to as a direct message.</summary>
    SlackMember = 3,

    /// <summary>A Slack channel a group gave.</summary>
    SlackChannel = 4,

    /// <summary>A person in Teams, written to in their chat with the bot.</summary>
    TeamsUser = 5,

    /// <summary>A Teams channel a group gave.</summary>
    TeamsChannel = 6
}

/// <summary>Whether a destination may be sent to yet.</summary>
public enum DestinationConnection
{
    /// <summary>Asked for, and waiting for its owner to prove the address answers.</summary>
    Pending = 1,

    Connected = 2
}
