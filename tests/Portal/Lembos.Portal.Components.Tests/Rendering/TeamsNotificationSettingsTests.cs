using System.Security.Claims;
using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Notifications;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// Teams on the notification settings tab (ADR019): the reader's own, connected by their email and the code the bot
/// sends them, and a group's channel, added by its link.
/// </summary>
[TestClass]
public class TeamsNotificationSettingsTests : PortalTestContext
{
    private const string Email = "ada@acme.test";
    private const string ChannelLink =
        "https://teams.microsoft.com/l/channel/19%3aa1b2c3%40thread.tacv2/Alerts?groupId=11111111-1111-1111-1111-111111111111&tenantId=00000000-0000-0000-0000-000000000001";

    private static readonly Guid GroupId = Guid.CreateVersion7();
    private static readonly Guid DestinationId = Guid.CreateVersion7();

    private IRenderedComponent<MudPopoverProvider> _popovers = null!;
    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private static object MyTeams(string connection) => new
    {
        Channel = "Teams",
        Topics = new[] { "PlanApprovalNeeded" },
        Address = connection == "None"
            ? null
            : Stub.ForShape<IPersonalChannelFields, ITeamsUserAddressFields>("Address", new
            {
                Type = "TeamsUser",
                ObjectId = "6f1c2d3e-0000-4000-8000-000000000001",
                Name = "Ada Lovelace"
            }),
        Connection = connection
    };

    private static object TeamsChannel() => new
    {
        Id = DestinationId,
        Channel = "Teams",
        Address = Stub.ForShape<INotificationDestinationFields, ITeamsChannelAddressFields>("Address", new
        {
            Type = "TeamsChannel",
            ChannelId = "19:a1b2c3@thread.tacv2",
            Name = "Platform › Alerts"
        }),
        Topics = new[] { "InstanceWorkFailed" },
        IncludeSubgroups = true,
        Connection = "Pending"
    };

    private IRenderedComponent<NotificationSettingsTab> Render(string[] channels, object[] personal, params object[] destinations)
    {
        Authorization.SetClaims(
            new Claim(LembosClaims.Permission, PermissionNames.OrganizationNotificationsRead),
            new Claim(LembosClaims.Permission, PermissionNames.OrganizationGroupsWrite),
            new Claim("email", Email));

        Answers[typeof(IGetMyNotificationSettingsResult)] = Stub.Of<IGetMyNotificationSettingsResult>(new
        {
            MyNotificationSettings = Stub.For<IGetMyNotificationSettingsResult>("MyNotificationSettings", new
            {
                Channels = channels,
                Personal = Stub.ListFor<INotificationSettingsFields>("Personal", personal),
                Groups = Stub.ListFor<INotificationSettingsFields>("Groups", new
                {
                    GroupId,
                    GroupName = "Runtime Squad",
                    CanChange = true,
                    Destinations = Stub.ListFor<IGroupNotificationSettingsFields>("Destinations", destinations)
                })
            })
        });

        _popovers = Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
        return Render<NotificationSettingsTab>();
    }

    private void Open(string dialog, string? subject = null) =>
        Navigation.NavigateTo($"/notifications?tab={TabKeys.Settings}&dialog={dialog}{(subject is null ? "" : $"&for={subject}")}");

    /// <summary>What each button says, its mark's first word joined back to the rest.</summary>
    private static List<string> Buttons(IRenderedComponent<NotificationSettingsTab> tab) =>
        [.. tab.FindAll("button").Select(button => button.TextContent.Trim())];

    private Task Press(string label) =>
        _dialogs.FindAll("button").Single(button => button.TextContent.Contains(label)).ClickAsync(new MouseEventArgs());

    // Why: until the reader connects it Teams has nobody to message; the one thing to offer is connecting it, by the name
    // the site's guide uses.
    [TestMethod]
    public void TeamsOffered_IsConnectedFromTheReadersOwnCard()
    {
        var tab = Render(["Email", "Teams"], [MyTeams("None")]);

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("Connect your Teams", Buttons(tab));
            Assert.Contains("brands/teams.svg", tab.Markup);
            Assert.DoesNotContain("Edit Teams", Buttons(tab));
        });
    }

    // Why: Entra finds a person by the email they sign in with, which is most often their Lembos one; a blank field asks
    // them to type what the Portal already knows, and the code goes wherever the field says.
    [TestMethod]
    public async Task ConnectingTeams_StartsFromTheReadersEmail_AndSendsIt()
    {
        // Given
        Open("connect-my-teams");
        Render(["Email", "Teams"], [MyTeams("None")]);
        _dialogs.WaitForAssertion(() => Assert.AreEqual(Email, _dialogs.Find("input[type=email]").GetAttribute("value")));

        // When
        await Press("Send me a code");

        // Then
        var sent = Sent.OfType<SetMyNotificationAddressInput>().Single();
        Assert.AreEqual(Email, sent.Address.TeamsUser!.Email);
        Assert.IsNull(sent.Address.SlackMember);
    }

    // Why: a pending Teams waits on a code only Teams has; the menu says how to enter it or have another sent, and moves it
    // by email — Teams knows nobody by a member id.
    [TestMethod]
    public async Task APendingTeams_IsEditedAsSlackIs_ByEmail()
    {
        // Given
        var tab = Render(["Email", "Teams"], [MyTeams("Pending")]);
        tab.WaitForAssertion(() => Assert.Contains("Edit Teams", Buttons(tab)));

        // When
        await tab.FindAll("button").Single(button => button.TextContent.Contains("Edit Teams")).ClickAsync(new MouseEventArgs());

        // Then
        _popovers.WaitForAssertion(() => Assert.IsNotEmpty(_popovers.FindAll(".mud-menu-item")));
        Assert.AreSequenceEqual(
            ["Enter the code", "Send a new code", "Change email", "Disconnect"],
            _popovers.FindAll(".mud-menu-item").Select(item => item.TextContent.Trim()).ToList());
    }

    // Why: Slack's and Teams' sheets are opened by address; one key for both would open the other's code sheet.
    [TestMethod]
    public void EnteringTheTeamsCode_ConnectsTeams()
    {
        Open("enter-my-teams-code");
        Render(["Teams"], [MyTeams("Pending")]);

        _dialogs.WaitForAssertion(() => Assert.Contains("Enter the code sent to your Teams.", _dialogs.Markup));
    }

    // Why: a button for a channel the installation cannot post in opens a sheet whose every answer is a refusal.
    [TestMethod]
    [DataRow(new[] { "Email", "Slack", "Teams" }, true)]
    [DataRow(new[] { "Email", "Slack" }, false)]
    public void AddTeamsChannel_IsOffered_OnlyWhenTheInstallationPostsInTeams(string[] channels, bool offered)
    {
        var tab = Render(channels, []);

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("Add Slack channel", Buttons(tab));
            Assert.AreEqual(offered, Buttons(tab).Contains("Add Teams channel"));
        });
    }

    // Why: Teams lets anybody copy a channel's link and nothing else that names both the channel and its team; the sheet
    // says where it is, and that the app has to be in the team, before the server has to refuse it.
    [TestMethod]
    public async Task AddingATeamsChannel_TakesItsLink()
    {
        // Given
        Open("add-group-teams", GroupId.ToString());
        Render(["Teams"], []);
        _dialogs.WaitForAssertion(() =>
        {
            Assert.Contains("Get link to channel", _dialogs.Markup);
            Assert.Contains("private channels cannot be used", _dialogs.Markup);
        });

        // When
        await _dialogs.Find("input[type=url]").ChangeAsync(new ChangeEventArgs { Value = ChannelLink });
        await Press("Add and send a code");

        // Then
        var sent = Sent.OfType<AddGroupNotificationDestinationInput>().Single();
        Assert.AreEqual(ChannelLink, sent.Address.TeamsChannel!.Link);
        Assert.IsNull(sent.Address.SlackChannel);
        Assert.AreEqual(GroupId, sent.GroupId);
    }

    // Why: a Teams channel's id is a long opaque string; the row and its sheets name it as people do, team and channel.
    [TestMethod]
    public void ATeamsChannel_IsNamedByItsTeamAndChannel()
    {
        var tab = Render(["Teams"], [], TeamsChannel());

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("Platform › Alerts", tab.Markup);
            Assert.IsNotEmpty(tab.FindAll("button[aria-label='Edit Platform › Alerts']"));
        });
    }
}
