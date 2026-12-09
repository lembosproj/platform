using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Notifications;
using Lembos.Portal.Components.Notifications.Dialogs;
using Lembos.Portal.Components.Shared.Notifications;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// A group's address in its sheet: a draft and a fields component per channel, each draft sent as its own type's member,
/// and every address shown as people know it.
/// </summary>
[TestClass]
public class GroupAddressDraftTests
{
    // Why: the sheet draws the fields of the channel its button named. One with no draft, or whose fields edit another
    // type's draft, would open a sheet that fails as it renders.
    [TestMethod]
    public void EveryChannel_HasADraft_AndFieldsThatEditIt()
    {
        Assert.AreSequenceEqual(
            [NotificationChannels.Email, NotificationChannels.Slack, NotificationChannels.Teams],
            [.. GroupAddressTypes.All.Select(type => type.Channel)]);

        foreach (var type in GroupAddressTypes.All)
        {
            var draft = type.NewDraft();

            Assert.AreEqual(typeof(GroupAddressFieldsBase<>).MakeGenericType(draft.GetType()), type.Fields.BaseType, type.Channel);
        }
    }

    // Why: the input is @oneOf and the server reads the member as the type. A draft sending another type's member would
    // add an email address as a Slack channel; its type is also the key its refusals come back under.
    [TestMethod]
    public void EachDraft_IsSentAsItsOwnTypesMemberAlone()
    {
        foreach (var type in GroupAddressTypes.All)
        {
            var draft = type.NewDraft();
            var input = draft.ToInput();
            var set = input.GetType().GetProperties().Where(property => property.GetValue(input) is not null);

            Assert.AreSequenceEqual([draft.Type], [.. set.Select(property => property.Name)], type.Channel);
        }
    }

    [TestMethod]
    public void AValueTyped_IsSentTrimmed()
    {
        // Given
        var draft = new TeamsChannelAddressDraft { Link = " https://teams.microsoft.com/l/channel/x " };

        // Then
        Assert.AreEqual("https://teams.microsoft.com/l/channel/x", draft.ToInput().TeamsChannel!.Link);
    }

    // Why: a Teams channel's id is a long opaque string, and a Slack id says nothing to a reader. A chat is shown by the name
    // it had when added, with the id beside it; an email by itself, with nothing repeated.
    [TestMethod]
    public void AnAddress_IsShownByItsName_WithItsIdBehind()
    {
        // Given
        var channel = Stub.Of<IChannelAddress>(new { Type = "TeamsChannel", ChannelId = "19:a1b2@thread.tacv2", Name = "Platform › Alerts" });
        var unnamed = Stub.Of<IChannelAddress>(new { Type = "TeamsChannel", ChannelId = "19:a1b2@thread.tacv2" });
        var email = Stub.Of<IEmailAddress>(new { Type = "Email", Email = "checkout@example.test" });

        // Then
        Assert.AreEqual(("Platform › Alerts", "19:a1b2@thread.tacv2"), (NotificationAddresses.Shown(channel), NotificationAddresses.Behind(channel)));
        Assert.AreEqual(("19:a1b2@thread.tacv2", null), (NotificationAddresses.Shown(unnamed), NotificationAddresses.Behind(unnamed)));
        Assert.AreEqual(("checkout@example.test", null), (NotificationAddresses.Shown(email), NotificationAddresses.Behind(email)));
    }

    /// <summary>An address as a page reads one: what every address has, and its type's own fields.</summary>
    /// <remarks>Declared here: the generated types that join the two are named after whichever operation is read first.</remarks>
    public interface IChannelAddress : INotificationAddressFields, ITeamsChannelAddressFields
    {
    }

    /// <inheritdoc cref="IChannelAddress"/>
    public interface IEmailAddress : INotificationAddressFields, IEmailAddressFields
    {
    }
}
