using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

[TestClass]
public class ServiceAccountReachTests
{
    public TestContext TestContext { get; set; } = null!;

    private OrchestratorDatabase _database = null!;
    private Guid _actorId;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _actorId = TestData.SeedPrincipals(_database.Context).Actor.Id;
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<ServiceAccount> SeedAccountAsync(bool reachesWholeOrganization = false)
    {
        var account = new ServiceAccount(
            BuiltInServiceAccounts.ExecutionAgent.Name, createdById: _actorId,
            reachesWholeOrganization: reachesWholeOrganization);
        _database.Context.Principals.Add(account);
        await _database.Context.SaveChangesAsync(TestContext.CancellationToken);
        return account;
    }

    private async Task<Group> SeedGroupAsync(string name)
    {
        var group = new Group(name);
        _database.Context.Groups.Add(group);
        await _database.Context.SaveChangesAsync(TestContext.CancellationToken);
        return group;
    }

    private async Task<ServiceAccount> RereadAsync(Guid id)
    {
        await using var reading = _database.NewContext();
        return await reading.Principals.AsNoTracking().OfType<ServiceAccount>()
            .SingleAsync(account => account.Id == id, TestContext.CancellationToken);
    }

    [TestMethod]
    public async Task GrantServiceAccountReach_ToAnExistingGroup_IsStored()
    {
        // Given
        var account = await SeedAccountAsync();
        var group = await SeedGroupAsync("checkout");

        // When
        await using (var writing = _database.NewContext())
        {
            await new GrantServiceAccountReachCommandHandler(
                    new ServiceAccountRepository(writing), new GroupRepository(writing), new TestPrincipal(_actorId))
                .Handle(new GrantServiceAccountReachCommand(account.Id, group.Id), TestContext.CancellationToken);
            await writing.SaveChangesAsync(TestContext.CancellationToken);
        }

        // Then
        Assert.Contains(group.Id, (await RereadAsync(account.Id)).ScopeGroupIds);
    }

    // Why: the grant is an id rather than a navigation, so nothing else notices it naming nothing — and a grant
    // over a group that does not exist reads as reach on the Portal while reaching nothing.
    [TestMethod]
    public async Task GrantServiceAccountReach_ToAGroupThatDoesNotExist_IsRefused()
    {
        // Given
        var account = await SeedAccountAsync();
        await using var writing = _database.NewContext();

        // When
        var grant = async () => await new GrantServiceAccountReachCommandHandler(
                new ServiceAccountRepository(writing), new GroupRepository(writing), new TestPrincipal(_actorId))
            .Handle(new GrantServiceAccountReachCommand(account.Id, Guid.CreateVersion7()), TestContext.CancellationToken);

        // Then
        await Assert.ThrowsExactlyAsync<NotFoundException>(grant);
    }

    [TestMethod]
    public async Task RevokeServiceAccountOrganizationReach_NarrowsTheAccount()
    {
        // Given
        var account = await SeedAccountAsync(reachesWholeOrganization: true);

        // When
        await using (var writing = _database.NewContext())
        {
            await new RevokeServiceAccountOrganizationReachCommandHandler(
                    new ServiceAccountRepository(writing), new TestPrincipal(_actorId))
                .Handle(new RevokeServiceAccountOrganizationReachCommand(account.Id), TestContext.CancellationToken);
            await writing.SaveChangesAsync(TestContext.CancellationToken);
        }

        // Then
        Assert.IsFalse((await RereadAsync(account.Id)).ReachesWholeOrganization);
    }

    [TestMethod]
    public async Task GrantServiceAccountOrganizationReach_LetsTheAccountReachEverything()
    {
        // Given
        var account = await SeedAccountAsync();

        // When
        await using (var writing = _database.NewContext())
        {
            await new GrantServiceAccountOrganizationReachCommandHandler(
                    new ServiceAccountRepository(writing), new TestPrincipal(_actorId))
                .Handle(new GrantServiceAccountOrganizationReachCommand(account.Id), TestContext.CancellationToken);
            await writing.SaveChangesAsync(TestContext.CancellationToken);
        }

        // Then
        Assert.IsTrue((await RereadAsync(account.Id)).ReachesWholeOrganization);
    }

    // Why: the platform principal's reach is the bypass; narrowing it must say so rather than appear to work.
    [TestMethod]
    public async Task RevokeServiceAccountOrganizationReach_OnThePlatformPrincipal_IsRefused()
    {
        // Given
        var platform = ServiceAccount.CreatePlatform(Guid.CreateVersion7(), "Lembos Platform");
        _database.Context.Principals.Add(platform);
        await _database.Context.SaveChangesAsync(TestContext.CancellationToken);
        await using var writing = _database.NewContext();

        // When
        var revoke = async () => await new RevokeServiceAccountOrganizationReachCommandHandler(
                new ServiceAccountRepository(writing), new TestPrincipal(_actorId))
            .Handle(new RevokeServiceAccountOrganizationReachCommand(platform.Id), TestContext.CancellationToken);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(revoke);
    }
}
