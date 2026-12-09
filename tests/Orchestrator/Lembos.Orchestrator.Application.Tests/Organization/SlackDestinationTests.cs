using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Notifications;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Lembos.Orchestrator.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>Slack as a person's own channel and as a group's, through the commands that set them (ADR019).</summary>
[TestClass]
public class SlackDestinationTests
{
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

    private static NotificationChannelResolver Offered(bool slack = true) =>
        new(slack
            ? new CredentialsConfig { Installation = { ["slack"] = new InstallationCredentialConfig { Type = "SlackApp", Notifications = true } } }
            : new CredentialsConfig());

    private async Task SetAddressAsync(string memberId, FakeSlack? slack = null)
    {
        await using var writing = _database.NewContext();
        await new SetMyNotificationAddressCommandHandler(
                new NotificationDestinationRepository(writing), Offered(), slack ?? new FakeSlack(), new NoTeams(),
                new TestPrincipal(_person))
            .Handle(new SetMyNotificationAddressCommand(new PersonalNotificationAddressInput(SlackMember: new SlackMemberAddressInput(memberId))),
                CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task<NotificationDestination> OwnSlackAsync()
    {
        // The channel is the address's to say, and the address is stored whole: asked once the person's are read.
        await using var reading = _database.NewContext();
        return (await reading.NotificationDestinations.AsNoTracking()
                .Where(destination => destination.OwnerId == _person)
                .ToListAsync())
            .Single(destination => destination.Channel == NotificationChannel.Slack);
    }

    // Why: the member id is what the person typed; their name, as Slack has it, is what the page shows — and nothing is
    // sent there until they enter the code the app messaged them.
    [TestMethod]
    public async Task GivingAMemberId_AddsAPendingSlack_NamedAsSlackNamesThem()
    {
        // When
        await SetAddressAsync("u0cdgu8nh99");

        // Then
        var own = await OwnSlackAsync();
        Assert.AreEqual(new SlackMemberAddress("U0CDGU8NH99", "Ada Lovelace"), own.Address);
        Assert.IsFalse(own.IsConnected);
        Assert.IsFalse(own.Wants(NotificationTopic.PlanApprovalNeeded), "nothing is wanted until it is connected");
    }

    // Why: the same id again is asking for the code again, not a second destination that would message them twice.
    [TestMethod]
    public async Task GivingTheSameMemberIdAgain_KeepsOneSlack()
    {
        // Given
        await SetAddressAsync("U0CDGU8NH99");

        // When
        await SetAddressAsync("U0CDGU8NH99");

        // Then
        await using var reading = _database.NewContext();
        Assert.AreEqual(1, await reading.NotificationDestinations.CountAsync(destination => destination.OwnerId == _person));
    }

    [TestMethod]
    public async Task AMemberSlackDoesNotHave_IsRefused_WithSlacksAnswer()
    {
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SetAddressAsync("U0NOBODY", new FakeSlack(refusal: "Slack has no member U0NOBODY.")));

        Assert.Contains("U0NOBODY", refused.Message);
    }

    // Why: a column of checkboxes for a Slack nobody connected would look like it sends somewhere.
    [TestMethod]
    public async Task ChoosingSlackTopics_BeforeGivingAnAddress_IsRefused()
    {
        await using var writing = _database.NewContext();
        var handler = new SetMyNotificationTopicsCommandHandler(
            new NotificationDestinationRepository(writing), Offered(), new TestPrincipal(_person));

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => handler.Handle(new SetMyNotificationTopicsCommand("Slack", ["InstanceWorkFailed"]), CancellationToken.None).AsTask());

        Assert.Contains("Slack", refused.Message);
    }

    // Why: a channel id mistyped, or a private channel the app was never invited to, refused as it is added rather than
    // as a code that never arrives.
    [TestMethod]
    public async Task AGroupsSlackChannel_IsAskedOfSlack_AndKeepsItsName()
    {
        // When
        await using (var writing = _database.NewContext())
        {
            await new AddGroupNotificationDestinationCommandHandler(
                    new NotificationDestinationRepository(writing), new GroupRepository(writing), Offered(), new FakeSlack(),
                    new NoTeams(), new TestOwnershipGuard(), new TestPrincipal(_person))
                .Handle(new AddGroupNotificationDestinationCommand(
                        _group, new GroupNotificationAddressInput(SlackChannel: new SlackChannelAddressInput("c0cd7uzj0dv")),
                        ["InstanceWorkFailed"]),
                    CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var added = await reading.NotificationDestinations.SingleAsync(destination => destination.OwnerId == _group);
        Assert.AreEqual(new SlackChannelAddress("C0CD7UZJ0DV", "#platform-notifications"), added.Address);
        Assert.IsFalse(added.IsConnected);
    }

    [TestMethod]
    public void SlackIsOffered_OnlyWhenTheInstallationNamesTheAppThatPosts()
    {
        Assert.Contains(NotificationChannel.Slack, Offered().Offered);
        Assert.DoesNotContain(NotificationChannel.Slack, Offered(slack: false).Offered);
    }

    private sealed class FakeSlack(string? refusal = null) : ISlackWorkspaceReader
    {
        public Task<string> NameOfAsync(DestinationOwner owner, string id, CancellationToken ct = default) =>
            refusal is not null
                ? throw new OrchestratorDomainException(refusal)
                : Task.FromResult(owner == DestinationOwner.Person ? "Ada Lovelace" : "#platform-notifications");
    }

    private sealed class NoTeams : ITeamsDirectoryReader
    {
        public Task<TeamsPerson> PersonAsync(string email, CancellationToken ct = default) =>
            throw new InvalidOperationException("Slack asks nothing of Teams.");

        public Task<string> ChannelAsync(TeamsChannelLink link, CancellationToken ct = default) =>
            throw new InvalidOperationException("Slack asks nothing of Teams.");
    }
}
