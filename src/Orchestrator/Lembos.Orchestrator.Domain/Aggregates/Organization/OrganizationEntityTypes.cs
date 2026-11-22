namespace Lembos.Orchestrator.Domain.Aggregates.Organization;

/// <summary>
/// The kebab-case type identifiers of the Organization aggregates, as they appear in
/// <see cref="SeedWork.EntityRef.Type"/> and <see cref="SeedWork.IDomainEvent.EntityType"/>.
/// </summary>
public static class OrganizationEntityTypes
{
    public const string User = "user";

    /// <summary>
    /// The type that ownership is expressed in. Everything owned belongs to a group, not to a person, so Delivery's
    /// selectors compare against this one Organization type.
    /// </summary>
    public const string Group = "group";

    public const string Role = "role";

    /// <summary>A type separate from a user's, so an audit entry can say whether a person or a machine acted.</summary>
    public const string ServiceAccount = "service-account";

    public const string Notification = "notification";

    public const string NotificationDestination = "notification-destination";

    public const string NotificationDelivery = "notification-delivery";
}
