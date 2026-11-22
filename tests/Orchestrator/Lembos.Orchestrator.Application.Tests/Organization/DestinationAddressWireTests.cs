using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Validation;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>
/// A destination's address on the way in and out: one member per type, and only the types its owner can have.
/// </summary>
[TestClass]
public sealed class DestinationAddressWireTests
{
    // Why: the member is the type, and so the channel. A member read as another channel would add an email address as a
    // Slack channel, and the installation's check of what it offers would ask about the wrong one.
    [TestMethod]
    public void EachMember_IsOnItsOwnChannel()
    {
        Assert.AreEqual(NotificationChannel.Email,
            DestinationAddressMapping.ChannelOf(new GroupDestinationAddressInput(Email: new EmailAddressInput("a@example.test"))));
        Assert.AreEqual(NotificationChannel.Slack,
            DestinationAddressMapping.ChannelOf(new GroupDestinationAddressInput(SlackChannel: new SlackChannelAddressInput("C0CD7UZJ0DV"))));
        Assert.AreEqual(NotificationChannel.Teams,
            DestinationAddressMapping.ChannelOf(new GroupDestinationAddressInput(TeamsChannel: new TeamsChannelAddressInput("https://x"))));
        Assert.AreEqual(NotificationChannel.Slack,
            DestinationAddressMapping.ChannelOf(new PersonalDestinationAddressInput(SlackMember: new SlackMemberAddressInput("U0CDGU8NH99"))));
        Assert.AreEqual(NotificationChannel.Teams,
            DestinationAddressMapping.ChannelOf(new PersonalDestinationAddressInput(TeamsUser: new TeamsUserAddressInput("a@example.test"))));
    }

    [TestMethod]
    public void AnAddressGivenAsNoTypeOrTwo_IsRefused()
    {
        // When
        Action none = () => DestinationAddressMapping.ChannelOf(new GroupDestinationAddressInput());
        Action two = () => DestinationAddressMapping.ChannelOf(new PersonalDestinationAddressInput(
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
            DestinationAddressMapping.ToModel(new AccountEmailAddress(), "ada@example.test"));
        Assert.AreEqual(new EmailAddressModel("checkout@example.test"),
            DestinationAddressMapping.ToModel(new EmailAddress("checkout@example.test"), "ada@example.test"));
        Assert.AreEqual(new SlackMemberAddressModel("U0CDGU8NH99", "Ada Lovelace"),
            DestinationAddressMapping.ToModel(new SlackMemberAddress("U0CDGU8NH99", "Ada Lovelace"), null));
        Assert.AreEqual(new SlackChannelAddressModel("C0CD7UZJ0DV", null),
            DestinationAddressMapping.ToModel(new SlackChannelAddress("C0CD7UZJ0DV"), null));
        Assert.AreEqual(new TeamsUserAddressModel("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", null),
            DestinationAddressMapping.ToModel(new TeamsUserAddress("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c"), null));
        Assert.AreEqual(new TeamsChannelAddressModel("19:a1b2c3@thread.tacv2", "Platform › Alerts"),
            DestinationAddressMapping.ToModel(new TeamsChannelAddress("19:a1b2c3@thread.tacv2", "Platform › Alerts"), null));
    }

    // Why: a sheet puts a refusal beside the field it names. Keyed by the member and its field, the Portal finds it under
    // the type's own field; a refusal for no named field would show only at the bottom of the sheet.
    [TestMethod]
    public void AnEmptyField_IsRefusedUnderItsMember()
    {
        // When
        var group = new AddGroupNotificationDestinationCommandValidator().Validate(new AddGroupNotificationDestinationCommand(
            Guid.CreateVersion7(), new GroupDestinationAddressInput(SlackChannel: new SlackChannelAddressInput(" ")),
            ["InstanceWorkFailed"]));
        var personal = new SetMyNotificationAddressCommandValidator().Validate(new SetMyNotificationAddressCommand(
            new PersonalDestinationAddressInput(TeamsUser: new TeamsUserAddressInput(""))));

        // Then
        Assert.AreEqual("Address.SlackChannel.ChannelId", group.Errors.Single().PropertyName);
        Assert.AreEqual("Address.TeamsUser.Email", personal.Errors.Single().PropertyName);
    }
}
