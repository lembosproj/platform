using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

/// <summary>A Teams channel as its link names it: the link is what Teams hands a person, the ids are what is kept (ADR019).</summary>
[TestClass]
public class TeamsChannelLinkTests
{
    private const string Link =
        "https://teams.microsoft.com/l/channel/19%3aa1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6%40thread.tacv2/Platform%20alerts"
        + "?groupId=02BD9FD6-8F93-4758-87C3-1FB73740A315&tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47";

    // Why: the channel's id is in the link's path and nowhere else a person can see it, URL-encoded; the team's and the
    // tenant's only in its query.
    [TestMethod]
    public void AChannelsLink_NamesItsChannel_ItsTeam_AndItsTenant()
    {
        // When
        var link = TeamsChannelLink.Parse($"  {Link}  ");

        // Then
        Assert.AreEqual("19:a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6@thread.tacv2", link.ChannelId);
        Assert.AreEqual("02bd9fd6-8f93-4758-87c3-1fb73740a315", link.TeamId);
        Assert.AreEqual("72f988bf-86f1-41af-91ab-2d7cd011db47", link.TenantId);
    }

    // Why: Microsoft 365 is moving Teams to its own host; a link copied there is the same link.
    [TestMethod]
    public void ALinkFromTeamsNewHost_IsTheSame() =>
        Assert.AreEqual(
            TeamsChannelLink.Parse(Link),
            TeamsChannelLink.Parse(Link.Replace("teams.microsoft.com", "teams.cloud.microsoft", StringComparison.Ordinal)));

    // Why: a team's own link names no channel; taken for its General, a team would be posted to where nobody chose.
    [TestMethod]
    [DataRow("https://teams.microsoft.com/l/team/19%3aa1b2%40thread.tacv2/conversations?groupId=02bd9fd6-8f93-4758-87c3-1fb73740a315&tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47")]
    [DataRow("https://example.test/l/channel/19%3aa1b2%40thread.tacv2/General?groupId=02bd9fd6-8f93-4758-87c3-1fb73740a315&tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47")]
    [DataRow("http://teams.microsoft.com/l/channel/19%3aa1b2%40thread.tacv2/General?groupId=02bd9fd6-8f93-4758-87c3-1fb73740a315&tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47")]
    [DataRow("19:a1b2c3d4@thread.tacv2")]
    public void AnythingButAChannelsLink_IsRefused_SayingHowToCopyOne(string given) =>
        Assert.Contains("Get link to channel", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => TeamsChannelLink.Parse(given)).Message);

    // Why: without the tenant a link cannot be told from another organisation's; without the team, the bot cannot be
    // asked whether it is in it.
    [TestMethod]
    [DataRow("groupId=02bd9fd6-8f93-4758-87c3-1fb73740a315", "tenant")]
    [DataRow("tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47", "team")]
    [DataRow("groupId=checkout&tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47", "team")]
    public void ALinkCutShort_IsRefused_SayingWhatItLacks(string query, string expected) =>
        Assert.Contains(expected, Assert.ThrowsExactly<OrchestratorDomainException>(
            () => TeamsChannelLink.Parse($"https://teams.microsoft.com/l/channel/19%3aa1b2%40thread.tacv2/General?{query}")).Message);

    [TestMethod]
    public void ALinkToAChat_IsRefusedAsNoChannel() =>
        Assert.Contains("channel id", Assert.ThrowsExactly<OrchestratorDomainException>(() => TeamsChannelLink.Parse(
            "https://teams.microsoft.com/l/channel/19%3ameeting_abc%40thread.v2/Chat?groupId=02bd9fd6-8f93-4758-87c3-1fb73740a315"
            + "&tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47")).Message);
}
