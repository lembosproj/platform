using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.ReadStores;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;

namespace Lembos.Orchestrator.Application.Tests.Authorization;

/// <summary>
/// The second authorization layer, resolved the way it is resolved in production.
/// </summary>
/// <remarks>
/// <c>OwnershipAuthority</c> has its own tests for the rule; these are about the half that had none. Reach was
/// previously read from a token claim that nothing ever wrote, so the rule was being handed an empty set on
/// every request and answered false for every principal — a total write outage that no test could see, because
/// every test that touched ownership supplied the group ids itself.
/// <para>
/// So these go through the real store against a real database: a principal reaches something here only if the
/// rows say so.
/// </para>
/// </remarks>
[TestClass]
public class OwnershipReachTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>The guard as composed, for a principal and optionally the machine acting for them.</summary>
    private OwnershipGuard GuardFor(Guid principalId, Guid? actorId = null)
    {
        var principal = new TestPrincipal(principalId) { ActorId = actorId };

        return new OwnershipGuard(
            new CurrentPrincipalReach(principal, new PrincipalReachStore(_database.Context)),
            new GroupRepository(_database.Context),
            new RefusalNames(_database.Context));
    }

    private Task EnsureReachesAsync(Guid principalId, Guid ownerGroupId, Guid? actorId = null) =>
        GuardFor(principalId, actorId).EnsureReachesAsync(ownerGroupId, "the thing").AsTask();

    private User SeedUser(string name = "ada", params Group[] groups)
    {
        var user = new User($"{name}", $"{name}@example.test");
        _database.Context.Users.Add(user);

        foreach (var group in groups)
            group.AddMember(user, null);

        _database.Context.SaveChanges();
        return user;
    }

    private Group SeedGroup(string name, Guid? parentId = null)
    {
        var group = new Group(name, null, parentId);
        _database.Context.Groups.Add(group);
        _database.Context.SaveChanges();
        return group;
    }

    // Why: the case that was broken in production. A member of the owning group is the most ordinary
    // authorized caller there is, and until reach was resolved from these rows they were refused.
    [TestMethod]
    public async Task AMemberOfTheOwningGroup_Reaches()
    {
        var owner = SeedGroup("payments");
        var member = SeedUser("ada", owner);

        await EnsureReachesAsync(member.Id, owner.Id);
    }

    // Why: authority inherits downward (ADR006), and that is the half of the rule a flat membership check
    // would silently drop — a department would stop reaching its own teams' work.
    [TestMethod]
    public async Task AMemberOfAnAncestorGroup_Reaches()
    {
        var parent = SeedGroup("engineering");
        var child = SeedGroup("payments", parent.Id);
        var member = SeedUser("grace", parent);

        await EnsureReachesAsync(member.Id, child.Id);
    }

    // Why: the direction that must not invert. A member of a leaf team reaching the department above it
    // would make adding one person to one team a grant over the whole organisation.
    [TestMethod]
    public async Task AMemberOfAChildGroup_DoesNotReachTheParent()
    {
        var parent = SeedGroup("engineering");
        var child = SeedGroup("payments", parent.Id);
        var member = SeedUser("ada", child);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(() => EnsureReachesAsync(member.Id, parent.Id));
    }

    [TestMethod]
    public async Task ANonMember_IsRefused()
    {
        var owner = SeedGroup("payments");
        var stranger = SeedUser("mallory");

        var exception = await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => EnsureReachesAsync(stranger.Id, owner.Id));

        Assert.Contains("the thing", exception.Message);
    }

    // Why: sibling teams are not each other's business, and reach is tested against the owner's ancestors
    // rather than against shared ancestry — so a common parent must not connect them.
    [TestMethod]
    public async Task ASiblingGroupsMember_IsRefused()
    {
        var parent = SeedGroup("engineering");
        var owner = SeedGroup("payments", parent.Id);
        var sibling = SeedGroup("search", parent.Id);
        var member = SeedUser("ada", sibling);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(() => EnsureReachesAsync(member.Id, owner.Id));
    }

    // Why: a machine is never a group member — it is granted subtrees instead — so its reach arrives from a
    // different column and has to be read there or it holds nothing at all.
    [TestMethod]
    public async Task AServiceAccountReaches_WhereItsScopeWasGranted()
    {
        var parent = SeedGroup("engineering");
        var owner = SeedGroup("payments", parent.Id);

        var account = new ServiceAccount("ci", createdById: PlatformSeed(), scopeGroupIds: [parent.Id]);
        _database.Context.Principals.Add(account);
        await _database.Context.SaveChangesAsync();

        // Granted the parent, so the grant covers the subtree beneath it.
        await EnsureReachesAsync(account.Id, owner.Id);
    }

    [TestMethod]
    public async Task AServiceAccountWithoutTheScope_IsRefused()
    {
        var owner = SeedGroup("payments");
        var elsewhere = SeedGroup("search");

        var account = new ServiceAccount("ci", createdById: PlatformSeed(), scopeGroupIds: [elsewhere.Id]);
        _database.Context.Principals.Add(account);
        await _database.Context.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<ForbiddenException>(() => EnsureReachesAsync(account.Id, owner.Id));
    }

    // Why: the default for the platform's own machines. A grant over named subtrees misses every top-level
    // group created afterwards, which is how the Execution Agent came to reach nothing on a fresh installation.
    [TestMethod]
    public async Task AServiceAccountReachingTheWholeOrganization_ReachesAGroupCreatedAfterTheGrant()
    {
        var account = new ServiceAccount("Execution Agent", createdById: PlatformSeed(), reachesWholeOrganization: true);
        _database.Context.Principals.Add(account);
        await _database.Context.SaveChangesAsync();

        var later = SeedGroup("checkout");

        await EnsureReachesAsync(account.Id, later.Id);
    }

    // Why: switching it off is the operator narrowing the machine, and a narrowing that went on reaching
    // everything would be the grant-shaped bypass this was built not to be.
    [TestMethod]
    public async Task AServiceAccountWhoseOrganizationReachWasRevoked_ReachesOnlyItsSubtrees()
    {
        var granted = SeedGroup("payments");
        var elsewhere = SeedGroup("search");

        var account = new ServiceAccount(
            "Execution Agent", createdById: PlatformSeed(), scopeGroupIds: [granted.Id], reachesWholeOrganization: true);
        account.RevokeOrganizationReach(modifiedById: null);
        _database.Context.Principals.Add(account);
        await _database.Context.SaveChangesAsync();

        await EnsureReachesAsync(account.Id, granted.Id);
        await Assert.ThrowsExactlyAsync<ForbiddenException>(() => EnsureReachesAsync(account.Id, elsewhere.Id));
    }

    // Why: the AI Agent Runner reaches the whole organisation by default so that delegation leaves the person's
    // reach as the answer — which only holds if intersection still refuses what the person does not reach.
    [TestMethod]
    public async Task ADelegatedRequest_ByAnAgentReachingTheWholeOrganization_IsBoundedByTheSubject()
    {
        var owner = SeedGroup("payments");
        var elsewhere = SeedGroup("search");
        var member = SeedUser("ada", owner);

        var agent = new ServiceAccount("agent", createdById: member.Id, reachesWholeOrganization: true);
        _database.Context.Principals.Add(agent);
        await _database.Context.SaveChangesAsync();

        await EnsureReachesAsync(member.Id, owner.Id, actorId: agent.Id);
        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => EnsureReachesAsync(member.Id, elsewhere.Id, actorId: agent.Id));
    }

    // Why: the one remaining bypass, and it belongs to a named row rather than to a claim. The platform's own
    // principal belongs to no group, so without this it would reach nothing and its background work would stop.
    [TestMethod]
    public async Task ThePlatformPrincipal_ReachesEverything()
    {
        var owner = SeedGroup("payments");
        var platform = ServiceAccount.CreatePlatform(Guid.CreateVersion7(), "Lembos Platform");
        _database.Context.Principals.Add(platform);
        await _database.Context.SaveChangesAsync();

        await EnsureReachesAsync(platform.Id, owner.Id);
    }

    // Why: a refusal is read by the person refused. "resource:" and an id names neither them nor the thing, so
    // they could not tell whether they were refused the right thing, or which of two principals was refused.
    [TestMethod]
    public async Task ARefusal_NamesWhoWasRefusedAndWhatByName()
    {
        // Given
        var owner = SeedGroup("payments");
        var stranger = SeedUser("mallory");
        var system = TestData.SoftwareSystem(owner.Id, stranger.Id);
        var component = TestData.Component(owner.Id, stranger.Id, system.Id, "checkout-api");
        _database.Context.SoftwareSystems.Add(system);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        // When
        var exception = await Assert.ThrowsExactlyAsync<ForbiddenException>(() => GuardFor(stranger.Id)
            .EnsureReachesAsync(owner.Id, component.ToRef(), name => $"the spec of {name}").AsTask());

        // Then
        Assert.StartsWith("mallory does not own 'the spec of default/checkout-api'", exception.Message);
    }

    // Why: on a delegated request the actor may be the one refused, and naming the person instead would send
    // them looking at their own groups for a problem that is the agent's grant.
    [TestMethod]
    public async Task ADelegatedRefusal_NamesTheActorThatWasRefused()
    {
        var owner = SeedGroup("payments");
        var elsewhere = SeedGroup("search");
        var member = SeedUser("ada", owner);

        var agent = new ServiceAccount("agent", createdById: member.Id, scopeGroupIds: [elsewhere.Id]);
        _database.Context.Principals.Add(agent);
        await _database.Context.SaveChangesAsync();

        var exception = await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => EnsureReachesAsync(member.Id, owner.Id, actorId: agent.Id));

        Assert.StartsWith("agent does not own 'the thing'", exception.Message);
    }

    // Why: delegation intersects, never substitutes (ADR006). The person reaches this, the agent does not, and
    // the request is performed by the agent — so it must be refused rather than borrowing the person's reach.
    [TestMethod]
    public async Task ADelegatedRequest_IsRefusedWhereTheActorDoesNotReach()
    {
        var owner = SeedGroup("payments");
        var elsewhere = SeedGroup("search");
        var member = SeedUser("ada", owner);

        var agent = new ServiceAccount("agent", createdById: member.Id, scopeGroupIds: [elsewhere.Id]);
        _database.Context.Principals.Add(agent);
        await _database.Context.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => EnsureReachesAsync(member.Id, owner.Id, actorId: agent.Id));
    }

    // Why: the other side of the same rule — narrowing must not become refusing. An agent granted the subtree
    // the person belongs to is exactly the delegation the platform is meant to allow.
    [TestMethod]
    public async Task ADelegatedRequest_IsAllowedWhereBothReach()
    {
        var parent = SeedGroup("engineering");
        var owner = SeedGroup("payments", parent.Id);
        var member = SeedUser("ada", owner);

        var agent = new ServiceAccount("agent", createdById: member.Id, scopeGroupIds: [parent.Id]);
        _database.Context.Principals.Add(agent);
        await _database.Context.SaveChangesAsync();

        await EnsureReachesAsync(member.Id, owner.Id, actorId: agent.Id);
    }

    // Why: an agent's own grant must not widen what it can do for somebody. The person reaches nothing here,
    // so neither does anything acting for them, however broadly the agent itself was scoped.
    [TestMethod]
    public async Task ADelegatedRequest_IsRefusedWhereTheSubjectDoesNotReach()
    {
        var owner = SeedGroup("payments");
        var stranger = SeedUser("mallory");

        var agent = new ServiceAccount("agent", createdById: stranger.Id, scopeGroupIds: [owner.Id]);
        _database.Context.Principals.Add(agent);
        await _database.Context.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => EnsureReachesAsync(stranger.Id, owner.Id, actorId: agent.Id));
    }

    /// <summary>An author for the seeded accounts, since CreatedById is a real foreign key.</summary>
    private Guid PlatformSeed()
    {
        var platform = ServiceAccount.CreatePlatform(Guid.CreateVersion7(), "Lembos Platform");
        _database.Context.Principals.Add(platform);
        _database.Context.SaveChanges();
        return platform.Id;
    }
}
