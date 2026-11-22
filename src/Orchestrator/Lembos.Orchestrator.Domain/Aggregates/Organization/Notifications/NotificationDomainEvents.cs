using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// Someone's inbox changed. After the commit, it tells their open pages to read it again (ADR019).
/// </summary>
/// <remarks>
/// Progress rather than a fact for the trail: the trail holds the event that the notification reflects, and nobody
/// else needs a record of a person reading their own inbox.
/// </remarks>
public record InboxChangedDomainEvent(Guid EntityId, Guid RecipientId) : IProgressEvent
{
    public string EntityType => OrganizationEntityTypes.Notification;
    public string EventName => "inbox-changed";

    public string Describe() => "A notification arrived, was answered or was read";
}

/// <summary>
/// A destination was added: a person's own email, connected at once, or an address waiting to be connected.
/// </summary>
public record NotificationDestinationAddedDomainEvent(
    Guid EntityId,
    string OwnerType,
    Guid OwnerId,
    string Channel,
    string? Address,
    IReadOnlyList<string> Topics) : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-added";

    public string Describe() => Address is { } address
        ? $"{EventWording.Term(Channel)} to {address} added for {Topics.Count} topic(s); waiting for its code"
        : $"Own {EventWording.Term(Channel)} turned on for {Topics.Count} topic(s)";
}

/// <summary>
/// Dispatched: a code is owed to the address, which proves it answers before anything else is sent there.
/// </summary>
public record NotificationDestinationConnectRequestedDomainEvent(Guid EntityId, string Address) : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-connect-requested";

    public string Describe() => $"A code was asked for, to be sent to {Address}";
}

/// <summary>A code was issued for the Worker to send there; it works until <paramref name="ExpiresAt"/>.</summary>
public record NotificationDestinationCodeIssuedDomainEvent(Guid EntityId, string Address, DateTimeOffset ExpiresAt)
    : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-code-issued";

    public string Describe() => $"A code was sent to {Address}";
}

public record NotificationDestinationConnectedDomainEvent(Guid EntityId, string? Address) : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-connected";

    public string Describe() => $"Connected{(Address is { } address ? $": {address} answered with its code" : "")}";
}

public record NotificationDestinationTopicsChangedDomainEvent(Guid EntityId, IReadOnlyList<string> Topics) : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-topics-changed";

    public string Describe() => Topics.Count == 0
        ? "Topics changed: none is sent here now"
        : $"Topics changed: {string.Join(", ", Topics.Select(EventWording.Term))}";
}

public record NotificationDestinationSubgroupsChangedDomainEvent(Guid EntityId, bool IncludeSubgroups) : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-subgroups-changed";

    public string Describe() => IncludeSubgroups ? "Now covers what subgroups own" : "No longer covers what subgroups own";
}

public record NotificationDestinationPausedDomainEvent(Guid EntityId, bool Paused) : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => Paused ? "notification-destination-paused" : "notification-destination-resumed";

    public string Describe() => Paused ? "Paused: nothing is sent here until it is resumed" : "Resumed";
}

public record NotificationDestinationRemovedDomainEvent(Guid EntityId, string OwnerType, string Channel, string? Address)
    : IDomainEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-removed";

    public string Describe() => Address is { } address
        ? $"{EventWording.Term(Channel)} to {address} removed"
        : $"Own {EventWording.Term(Channel)} turned off";
}

/// <summary>Dispatched: a notification is owed to a destination, and the Worker sends it (ADR019).</summary>
public record NotificationDeliveryOwedDomainEvent(Guid EntityId, Guid DestinationId) : IProgressEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDelivery;
    public string EventName => "notification-delivery-owed";

    public string Describe() => "A notification is owed to a destination, for the Worker to send";
}

/// <summary>
/// A notification's question was answered after its message was posted, so the post says so now (ADR019). Raised only
/// for a delivery whose post can be edited.
/// </summary>
public record NotificationDeliverySettledDomainEvent(Guid EntityId, Guid DestinationId) : IProgressEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDelivery;
    public string EventName => "notification-delivery-settled";

    public string Describe() => "A notification's question was answered, for its post to say so";
}

/// <summary>
/// What became of a code posted to connect a destination: entered, or replaced by a newer one (ADR019). It carries
/// where the post is and which service holds it, which is all the edit needs.
/// </summary>
/// <param name="OwnerType">A <c>DestinationOwner</c>: whose destination the code was for, which the post words.</param>
/// <param name="Channel">A <c>NotificationChannel</c>: Slack or Teams, whose post it is.</param>
/// <param name="Connected">True when the code connected it; false when a newer code replaced it.</param>
public record NotificationDestinationCodePostSettledDomainEvent(
    Guid EntityId,
    string OwnerType,
    string Channel,
    string PostedIn,
    string PostedAs,
    bool Connected) : IProgressEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDestination;
    public string EventName => "notification-destination-code-post-settled";

    public string Describe() => Connected
        ? "A destination was connected, for its code's post to say so"
        : "A newer code was sent, for the earlier one's post to say so";
}

/// <summary>
/// How sending a delivery went. Like the event that made it owed, it is progress: the trail already holds the event it
/// carried, and a page that shows the destination reads again on it.
/// </summary>
/// <param name="Status">A <c>DeliveryStatus</c>: <c>Sent</c>, <c>Failed</c> or <c>Skipped</c>.</param>
public record NotificationDeliveryRecordedDomainEvent(Guid EntityId, Guid DestinationId, string Status, string? Reason)
    : IProgressEvent
{
    public string EntityType => OrganizationEntityTypes.NotificationDelivery;
    public string EventName => "notification-delivery-recorded";

    public string Describe() => Reason is { } reason
        ? $"A notification's delivery was recorded as {Status}: {reason}"
        : $"A notification's delivery was recorded as {Status}";
}
