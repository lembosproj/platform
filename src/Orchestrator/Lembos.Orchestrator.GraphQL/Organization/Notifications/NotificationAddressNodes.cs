using Lembos.Orchestrator.Application.Organization.Notifications;

namespace Lembos.Orchestrator.GraphQL.Organization.Notifications;

// Where a destination sends: an interface with a type per type of address, each with only its own fields, read with a
// fragment; written as @oneOf, one member per type its owner can have (ADR009).

[InterfaceType<NotificationAddressModel>]
public static partial class NotificationAddressNode;

[ObjectType<AccountEmailAddressModel>]
public static partial class AccountEmailAddressNode;

[ObjectType<EmailAddressModel>]
public static partial class EmailAddressNode;

[ObjectType<SlackMemberAddressModel>]
public static partial class SlackMemberAddressNode;

[ObjectType<SlackChannelAddressModel>]
public static partial class SlackChannelAddressNode;

[ObjectType<TeamsUserAddressModel>]
public static partial class TeamsUserAddressNode;

[ObjectType<TeamsChannelAddressModel>]
public static partial class TeamsChannelAddressNode;

/// <summary>
/// A group's address as input: <c>@oneOf</c>, one member per type a group can have. It is declared here because the
/// Application layer references no Hot Chocolate. The mapping there also refuses any other count of members.
/// </summary>
public sealed class GroupNotificationAddressInputType : InputObjectType<GroupNotificationAddressInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<GroupNotificationAddressInput> descriptor) =>
        descriptor.OneOf();
}

/// <summary>The caller's own Slack or Teams address as input: <c>@oneOf</c>, like a group's address.</summary>
public sealed class PersonalNotificationAddressInputType : InputObjectType<PersonalNotificationAddressInput>
{
    protected override void Configure(IInputObjectTypeDescriptor<PersonalNotificationAddressInput> descriptor) =>
        descriptor.OneOf();
}
