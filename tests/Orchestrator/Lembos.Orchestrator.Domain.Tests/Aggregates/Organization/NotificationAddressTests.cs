using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

[TestClass]
public class NotificationAddressTests
{
    // Why: the type is the only thing that says which channel sends and whose the address is. A type that said another
    // channel would be sent by the wrong one, and one that said another owner could be given to a group as a person's.
    [TestMethod]
    public void EachType_SaysItsChannel_AndWhoseItCanBe()
    {
        // Given
        (NotificationAddress Address, NotificationChannel Channel, DestinationOwner Owner)[] types =
        [
            (new AccountEmailAddress(), NotificationChannel.Email, DestinationOwner.Person),
            (new EmailAddress("checkout@example.test"), NotificationChannel.Email, DestinationOwner.Group),
            (new SlackMemberAddress("U0CDGU8NH99"), NotificationChannel.Slack, DestinationOwner.Person),
            (new SlackChannelAddress("C0CD7UZJ0DV"), NotificationChannel.Slack, DestinationOwner.Group),
            (new TeamsUserAddress("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c"), NotificationChannel.Teams, DestinationOwner.Person),
            (new TeamsChannelAddress("19:a1b2c3@thread.tacv2"), NotificationChannel.Teams, DestinationOwner.Group)
        ];

        // Then
        Assert.HasCount(Enum.GetValues<NotificationAddressType>().Length, types);

        foreach (var (address, channel, owner) in types)
            Assert.AreEqual((channel, owner), (address.Channel, address.Owner), address.Type.ToString());
    }

    [TestMethod]
    public void AnEmailAddress_IsKeptTrimmed_InLowerCase()
    {
        // When
        var address = new EmailAddress(" Checkout@Example.TEST ");

        // Then
        Assert.AreEqual("checkout@example.test", address.Email);
        Assert.AreEqual("checkout@example.test", address.To);
    }

    [TestMethod]
    [DataRow("checkout")]
    [DataRow("@example.test")]
    [DataRow("checkout@")]
    [DataRow("check out@example.test")]
    [DataRow("a@b@example.test")]
    public void WhatIsNotAnEmailAddress_IsRefused(string email) =>
        Assert.Contains("is not an email address", Assert.ThrowsExactly<OrchestratorDomainException>(() => new EmailAddress(email)).Message);

    // Why: a name is for a page to show. Spaces kept would draw an empty label, and a name longer than its column would
    // fail the write that added the destination.
    [TestMethod]
    public void AChatsName_IsTrimmed_CutToItsLength_AndNoneWhenBlank()
    {
        // When
        var blank = new SlackChannelAddress("C0CD7UZJ0DV", "  ");
        var spaced = new SlackChannelAddress("C0CD7UZJ0DV", " #platform-alerts ");
        var long_ = new TeamsChannelAddress("19:a1b2c3@thread.tacv2", new string('a', NotificationAddress.NameMaxLength + 10));

        // Then
        Assert.IsNull(blank.Name);
        Assert.AreEqual("#platform-alerts", spaced.Name);
        Assert.HasCount(NotificationAddress.NameMaxLength, long_.Name!);
    }

    // Why: the account's email is read as it is when a message is sent; an address kept here would go on mailing an
    // address the person has since changed.
    [TestMethod]
    public void AnAccountsEmail_KeepsNoAddress() =>
        Assert.IsNull(new AccountEmailAddress().To);
}
