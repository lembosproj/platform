using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

[TestClass]
public class OrganizationRepositoryTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: Permissions are a closed set stored as a converted JSON column. If the converter wrote the
    // wrong form, Permission.Parse would throw on read — which is the intended failure. What must not
    // happen is a role coming back with a silently smaller permission set.
    [TestMethod]
    public async Task Role_RoundTripsItsPermissionSet()
    {
        var role = TestData.Role("reviewer",
        [
            Permission.CatalogComponentsRead,
            Permission.CatalogApisWrite,
            Permission.OrganizationUsersRead
        ]);
        _database.Context.Roles.Add(role);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Roles.SingleAsync(candidate => candidate.Id == role.Id);

        Assert.HasCount(3, stored.Permissions);
        Assert.Contains(Permission.CatalogComponentsRead, stored.Permissions);
        Assert.Contains(Permission.CatalogApisWrite, stored.Permissions);
        Assert.Contains(Permission.OrganizationUsersRead, stored.Permissions);
    }

    [TestMethod]
    public async Task Role_DuplicateName_IsRejectedByTheDatabase()
    {
        _database.Context.Roles.Add(TestData.Role("reviewer"));
        await _database.Context.SaveChangesAsync();

        _database.Context.Roles.Add(TestData.Role("reviewer"));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    // Why: email is the identity the Identity Server keys accounts on. A duplicate would give one
    // account two platform users racing for it.
    [TestMethod]
    public async Task User_DuplicateEmail_IsRejectedByTheDatabase()
    {
        _database.Context.Users.Add(new User("Ada", "ada@example.test"));
        await _database.Context.SaveChangesAsync();

        _database.Context.Users.Add(new User("Ada Again", "ada@example.test"));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    // Why: the members collection is a skip navigation behind an AsReadOnly() property. Without field
    // access EF adds to a throwaway wrapper and the membership silently never persists — which is
    // exactly the failure that would make ownership reach deny everything.
    [TestMethod]
    public async Task Group_MembershipPersistsThroughTheReadOnlyProjection()
    {
        var user = new User("Ada", "ada@example.test");
        var group = new Group("platform");
        _database.Context.Users.Add(user);
        _database.Context.Groups.Add(group);
        await _database.Context.SaveChangesAsync();

        group.AddMember(user, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Groups.Include(candidate => candidate.Members)
            .SingleAsync(candidate => candidate.Id == group.Id);

        Assert.HasCount(1, stored.Members);
        Assert.AreEqual(user.Id, stored.Members.Single().Id);
    }

    [TestMethod]
    public async Task Group_RemovingAMember_LeavesTheUserIntact()
    {
        var user = new User("Ada", "ada@example.test");
        var group = new Group("platform");
        _database.Context.Users.Add(user);
        _database.Context.Groups.Add(group);
        await _database.Context.SaveChangesAsync();

        var repository = new GroupRepository(_database.Context);
        var loaded = await repository.GetWithMembersAsync(group.Id);
        loaded!.AddMember(user, null);
        await _database.Context.SaveChangesAsync();

        loaded.RemoveMember(user.Id, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Groups.Include(candidate => candidate.Members)
            .SingleAsync(candidate => candidate.Id == group.Id);

        Assert.IsEmpty(stored.Members);
        Assert.IsNotNull(await reading.Users.FindAsync(user.Id));
    }

    // Why: role assignment is a plain join. Removing an assignment must never delete the role itself,
    // or unassigning a user would revoke that role for everyone.
    [TestMethod]
    public async Task User_RemovingARole_LeavesTheRoleIntact()
    {
        var user = new User("Ada", "ada@example.test");
        var role = TestData.Role();
        _database.Context.Users.Add(user);
        _database.Context.Roles.Add(role);
        await _database.Context.SaveChangesAsync();

        var repository = new UserRepository(_database.Context);
        var loaded = await repository.GetWithRolesAsync(user.Id);
        loaded!.AssignRole(role, null);
        await _database.Context.SaveChangesAsync();

        loaded.RemoveRole(role.Id, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Users.Include(candidate => candidate.Roles)
            .SingleAsync(candidate => candidate.Id == user.Id);

        Assert.IsEmpty(stored.Roles);
        Assert.IsNotNull(await reading.Roles.FindAsync(role.Id));
    }

    // Why: this chain is what every owned aggregate's authorization intersects against. It has to be
    // complete and nearest-first, or reach denies access it should allow.
    [TestMethod]
    public async Task GroupRepository_GetAncestorIds_ReturnsTheWholeChainNearestFirst()
    {
        var root = new Group("engineering");
        _database.Context.Groups.Add(root);
        await _database.Context.SaveChangesAsync();

        var middle = new Group("platform", parentGroupId: root.Id);
        _database.Context.Groups.Add(middle);
        await _database.Context.SaveChangesAsync();

        var leaf = new Group("delivery", parentGroupId: middle.Id);
        _database.Context.Groups.Add(leaf);
        await _database.Context.SaveChangesAsync();

        var repository = new GroupRepository(_database.Context);
        var chain = await repository.GetAncestorIdsAsync(leaf.Id);

        Assert.AreSequenceEqual([leaf.Id, middle.Id, root.Id], [.. chain]);
    }

    // Why: reach is the whole point of the chain, so it is asserted end to end here rather than only in
    // the domain tests — a repository that returned a truncated chain would pass those and fail here.
    [TestMethod]
    public async Task GroupRepository_AncestorChain_FeedsOwnershipReachDownward()
    {
        var root = new Group("engineering");
        _database.Context.Groups.Add(root);
        await _database.Context.SaveChangesAsync();
        var leaf = new Group("platform", parentGroupId: root.Id);
        _database.Context.Groups.Add(leaf);
        await _database.Context.SaveChangesAsync();

        var repository = new GroupRepository(_database.Context);
        var chain = await repository.GetAncestorIdsAsync(leaf.Id);

        // A member of the parent reaches what the child owns...
        Assert.IsTrue(OwnershipAuthority.Reaches([root.Id], leaf.Id, chain));
        // ...and a member of the child does not reach the parent's own chain.
        var rootChain = await repository.GetAncestorIdsAsync(root.Id);
        Assert.IsFalse(OwnershipAuthority.Reaches([leaf.Id], root.Id, rootChain));
    }

    [TestMethod]
    public async Task GroupRepository_GetAncestorIds_ForARootGroup_ReturnsOnlyItself()
    {
        var root = new Group("engineering");
        _database.Context.Groups.Add(root);
        await _database.Context.SaveChangesAsync();

        var repository = new GroupRepository(_database.Context);
        var chain = await repository.GetAncestorIdsAsync(root.Id);

        Assert.AreSequenceEqual([root.Id], [.. chain]);
    }

    // Why: tags and links are converted JSON on a non-catalog aggregate too, so the User/Group mapping
    // needs its own proof — it does not share CatalogMetadata.
    [TestMethod]
    public async Task User_RoundTripsTagsAndLinks()
    {
        var user = new User("Ada", "ada@example.test", "engineer",
            ["oncall", "platform"],
            [new Domain.Aggregates.EntityLink("https://slack.test/ada", "Slack", null, "chat")]);
        _database.Context.Users.Add(user);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Users.SingleAsync(candidate => candidate.Id == user.Id);

        Assert.AreSequenceEqual(["oncall", "platform"], [.. stored.Tags]);
        Assert.HasCount(1, stored.Links);
        Assert.AreEqual("https://slack.test/ada", stored.Links.Single().Url);
        Assert.AreEqual("chat", stored.Links.Single().Type);
    }
}
