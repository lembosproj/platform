using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Validation;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>
/// A destination's address on the way in and out: one member per type, and only the types its owner can have.
/// </summary>
[TestClass]
public sealed class NotificationAddressWireTests
{
    // Why: the member is the type, and so the channel. A member read as another channel would add an email address as a
    // Slack channel, and the installation's check of what it offers would ask about the wrong one.
    [TestMethod]
    public void EachMember_IsOnItsOwnChannel()
    {
        Assert.AreEqual(NotificationChannel.Email,
            NotificationAddressMapping.ChannelOf(new GroupNotificationAddressInput(Email: new EmailAddressInput("a@example.test"))));
        Assert.AreEqual(NotificationChannel.Slack,
            NotificationAddressMapping.ChannelOf(new GroupNotificationAddressInput(SlackChannel: new SlackChannelAddressInput("C0CD7UZJ0DV"))));
        Assert.AreEqual(NotificationChannel.Teams,
            NotificationAddressMapping.ChannelOf(new GroupNotificationAddressInput(TeamsChannel: new TeamsChannelAddressInput("https://x"))));
        Assert.AreEqual(NotificationChannel.Slack,
            NotificationAddressMapping.ChannelOf(new PersonalNotificationAddressInput(SlackMember: new SlackMemberAddressInput("U0CDGU8NH99"))));
        Assert.AreEqual(NotificationChannel.Teams,
            NotificationAddressMapping.ChannelOf(new PersonalNotificationAddressInput(TeamsUser: new TeamsUserAddressInput("a@example.test"))));
    }

    [TestMethod]
    public void AnAddressGivenAsNoTypeOrTwo_IsRefused()
    {
        // When
        Action none = () => NotificationAddressMapping.ChannelOf(new GroupNotificationAddressInput());
        Action two = () => NotificationAddressMapping.ChannelOf(new PersonalNotificationAddressInput(
            new SlackMemberAddressInput("U0CDGU8NH99"), new TeamsUserAddressInput("a@example.test")));

        // Then
        Assert.Contains("none was given", Assert.ThrowsExactly<OrchestratorDomainException>(none).Message);
        Assert.Contains("2 were given", Assert.ThrowsExactly<OrchestratorDomainException>(two).Message);
    }

    // Why: the Portal reads an address by its type's fragment. A model of another type would show a person's Slack as a
    // channel, and an account's email without the address it goes to now.
    [TestMethod]
    public void EachAddress_IsReadAsItsOwnTypesModel()
    {
        Assert.AreEqual(new AccountEmailAddressModel("ada@example.test"),
            NotificationAddressMapping.ToModel(new AccountEmailAddress(), "ada@example.test"));
        Assert.AreEqual(new EmailAddressModel("checkout@example.test"),
            NotificationAddressMapping.ToModel(new EmailAddress("checkout@example.test"), "ada@example.test"));
        Assert.AreEqual(new SlackMemberAddressModel("U0CDGU8NH99", "Ada Lovelace"),
            NotificationAddressMapping.ToModel(new SlackMemberAddress("U0CDGU8NH99", "Ada Lovelace"), null));
        Assert.AreEqual(new SlackChannelAddressModel("C0CD7UZJ0DV", null),
            NotificationAddressMapping.ToModel(new SlackChannelAddress("C0CD7UZJ0DV"), null));
        Assert.AreEqual(new TeamsUserAddressModel("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", null),
            NotificationAddressMapping.ToModel(new TeamsUserAddress("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c"), null));
        Assert.AreEqual(new TeamsChannelAddressModel("19:a1b2c3@thread.tacv2", "Platform › Alerts"),
            NotificationAddressMapping.ToModel(new TeamsChannelAddress("19:a1b2c3@thread.tacv2", "Platform › Alerts"), null));
    }

    // Why: a sheet puts a refusal beside the field it names. Keyed by the member and its field, the Portal finds it under
    // the type's own field; a refusal for no named field would show only at the bottom of the sheet.
    [TestMethod]
    public void AnEmptyField_IsRefusedUnderItsMember()
    {
        // When
        var group = new AddGroupNotificationDestinationCommandValidator().Validate(new AddGroupNotificationDestinationCommand(
            Guid.CreateVersion7(), new GroupNotificationAddressInput(SlackChannel: new SlackChannelAddressInput(" ")),
            ["InstanceWorkFailed"]));
        var personal = new SetMyNotificationAddressCommandValidator().Validate(new SetMyNotificationAddressCommand(
            new PersonalNotificationAddressInput(TeamsUser: new TeamsUserAddressInput(""))));

        // Then
        Assert.AreEqual("Address.SlackChannel.ChannelId", group.Errors.Single().PropertyName);
        Assert.AreEqual("Address.TeamsUser.Email", personal.Errors.Single().PropertyName);
    }
}
