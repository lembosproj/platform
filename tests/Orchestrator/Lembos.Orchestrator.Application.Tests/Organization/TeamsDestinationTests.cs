using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Notifications;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Lembos.Orchestrator.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>Teams as a person's own channel and as a group's, through the commands that set them (ADR019).</summary>
[TestClass]
public class TeamsDestinationTests
{
    private const string AdaObjectId = "6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c";
    private const string ChannelId = "19:a1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6@thread.tacv2";

    private const string ChannelLink =
        "https://teams.microsoft.com/l/channel/19%3aa1b2c3d4e5f6a7b8c9d0e1f2a3b4c5d6%40thread.tacv2/Alerts"
        + "?groupId=02bd9fd6-8f93-4758-87c3-1fb73740a315&tenantId=72f988bf-86f1-41af-91ab-2d7cd011db47";

    private OrchestratorDatabase _database = null!;
    private Guid _person;
    private Guid _group;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _person = actor.Id;
        _group = owner.Id;
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static NotificationChannelResolver Offered(bool teams = true) =>
        new(teams
            ? new CredentialsConfig { Installation = { ["teams"] = new InstallationCredentialConfig { Type = "TeamsBot", Notifications = true } } }
            : new CredentialsConfig());

    private async Task SetAddressAsync(string email, FakeTeams? teams = null)
    {
        await using var writing = _database.NewContext();
        await new SetMyNotificationAddressCommandHandler(
                new NotificationDestinationRepository(writing), Offered(), new NoSlack(), teams ?? new FakeTeams(),
                new TestPrincipal(_person))
            .Handle(new SetMyNotificationAddressCommand(new PersonalNotificationAddressInput(TeamsUser: new TeamsUserAddressInput(email))),
                CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task AddChannelAsync(string link, FakeTeams? teams = null)
    {
        await using var writing = _database.NewContext();
        await new AddGroupNotificationDestinationCommandHandler(
                new NotificationDestinationRepository(writing), new GroupRepository(writing), Offered(), new NoSlack(),
                teams ?? new FakeTeams(), new TestOwnershipGuard(), new TestPrincipal(_person))
            .Handle(new AddGroupNotificationDestinationCommand(
                    _group, new GroupNotificationAddressInput(TeamsChannel: new TeamsChannelAddressInput(link)), ["InstanceWorkFailed"]),
                CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    // Why: nobody knows their Entra object id; they give the email Entra knows them by, and the chat is opened by the id
    // Entra answers with — named as Entra names them, and sending nothing until they enter the code the bot sends.
    [TestMethod]
    public async Task GivingAnEmail_AddsAPendingTeams_ByTheObjectIdEntraKnowsThemBy()
    {
        // Given
        var teams = new FakeTeams();

        // When
        await SetAddressAsync(" Ada@Example.test ", teams);

        // Then
        await using var reading = _database.NewContext();
        var own = await reading.NotificationDestinations.AsNoTracking().SingleAsync(destination => destination.OwnerId == _person);
        Assert.AreEqual(new TeamsUserAddress(AdaObjectId, "Ada Lovelace"), own.Address);
        Assert.IsFalse(own.IsConnected);
        Assert.AreEqual("ada@example.test", Assert.ContainsSingle(teams.AskedFor));
    }

    // Why: the same person again is asking for the code again, not a second destination that would message them twice.
    [TestMethod]
    public async Task GivingTheSameEmailAgain_KeepsOneTeams()
    {
        // Given
        await SetAddressAsync("ada@example.test");

        // When
        await SetAddressAsync("ada@example.test");

        // Then
        await using var reading = _database.NewContext();
        Assert.AreEqual(1, await reading.NotificationDestinations.CountAsync(destination => destination.OwnerId == _person));
    }

    [TestMethod]
    public async Task APersonEntraDoesNotKnow_IsRefused_WithItsAnswer()
    {
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SetAddressAsync("nobody@example.test", new FakeTeams(refusal: "Microsoft Entra has nobody with the address nobody@example.test.")));

        Assert.Contains("nobody@example.test", refused.Message);
    }

    // Why: what is not an email is refused before Entra is asked, with a message that says so rather than Graph's.
    [TestMethod]
    public async Task AnAddressThatIsNoEmail_IsRefused_BeforeEntraIsAsked()
    {
        var teams = new FakeTeams();

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SetAddressAsync("U0CDGU8NH99", teams));

        Assert.Contains("not an email address", refused.Message);
        Assert.IsEmpty(teams.AskedFor);
    }

    // Why: the link is what Teams hands a person; the channel's id in it is what is kept, and the team's and channel's
    // names are what the page shows — asked of Teams before it is added, so a team the bot is not in is refused here.
    [TestMethod]
    public async Task AGroupsTeamsChannel_IsGivenByItsLink_AndKeepsItsIdAndItsName()
    {
        // Given
        var teams = new FakeTeams();

        // When
        await AddChannelAsync(ChannelLink, teams);

        // Then
        await using var reading = _database.NewContext();
        var added = await reading.NotificationDestinations.SingleAsync(destination => destination.OwnerId == _group);
        Assert.AreEqual(NotificationChannel.Teams, added.Channel);
        Assert.AreEqual(new TeamsChannelAddress(ChannelId, "Platform › Alerts"), added.Address);
        Assert.IsFalse(added.IsConnected);
        Assert.AreEqual("02bd9fd6-8f93-4758-87c3-1fb73740a315", Assert.ContainsSingle(teams.Linked).TeamId);
    }

    [TestMethod]
    public async Task TheSameChannelTwice_IsRefused_ByItsName()
    {
        await AddChannelAsync(ChannelLink);

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => AddChannelAsync(ChannelLink));

        Assert.Contains("Platform › Alerts", refused.Message);
    }

    [TestMethod]
    public async Task AnythingButAChannelsLink_IsRefused_BeforeTeamsIsAsked()
    {
        var teams = new FakeTeams();

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => AddChannelAsync(ChannelId, teams));

        Assert.Contains("Get link to channel", refused.Message);
        Assert.IsEmpty(teams.Linked);
    }

    [TestMethod]
    public void TeamsIsOffered_OnlyWhenTheInstallationNamesTheBotThatPosts()
    {
        Assert.Contains(NotificationChannel.Teams, Offered().Offered);
        Assert.DoesNotContain(NotificationChannel.Teams, Offered(teams: false).Offered);
    }

    [TestMethod]
    public async Task TeamsNotSetUp_IsRefused_SayingItNeedsTheBot()
    {
        await using var writing = _database.NewContext();
        var handler = new SetMyNotificationAddressCommandHandler(
            new NotificationDestinationRepository(writing), Offered(teams: false), new NoSlack(), new FakeTeams(),
            new TestPrincipal(_person));

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => handler.Handle(
                new SetMyNotificationAddressCommand(new PersonalNotificationAddressInput(TeamsUser: new TeamsUserAddressInput("ada@example.test"))),
                CancellationToken.None).AsTask());

        Assert.Contains("Teams bot", refused.Message);
    }

    private sealed class FakeTeams(string? refusal = null) : ITeamsDirectoryReader
    {
        public List<string> AskedFor { get; } = [];

        public List<TeamsChannelLink> Linked { get; } = [];

        public Task<TeamsPerson> PersonAsync(string email, CancellationToken ct = default)
        {
            AskedFor.Add(email);

            return refusal is not null
                ? throw new OrchestratorDomainException(refusal)
                : Task.FromResult(new TeamsPerson(AdaObjectId.ToUpperInvariant(), "Ada Lovelace"));
        }

        public Task<string> ChannelAsync(TeamsChannelLink link, CancellationToken ct = default)
        {
            Linked.Add(link);

            return refusal is not null
                ? throw new OrchestratorDomainException(refusal)
                : Task.FromResult("Platform › Alerts");
        }
    }

    private sealed class NoSlack : ISlackWorkspaceReader
    {
        public Task<string> NameOfAsync(DestinationOwner owner, string id, CancellationToken ct = default) =>
            throw new InvalidOperationException("Teams asks nothing of Slack.");
    }
}
