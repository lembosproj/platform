using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Infrastructure.ReadStores.Organization;

namespace Lembos.Orchestrator.Application.Tests.ReadStores;

[TestClass]
public class OrganizationReadStoreTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    [TestMethod]
    public async Task UserReadStore_GetById_ProjectsRolesGroupsTagsAndLinks()
    {
        var user = new User("Ada", "ada@example.test", "engineer", ["oncall"],
            [new Domain.Aggregates.EntityLink("https://slack.test/ada", "Slack", null, "chat")]);
        var role = TestData.Role();
        var group = new Group("platform");
        _database.Context.Users.Add(user);
        _database.Context.Roles.Add(role);
        _database.Context.Groups.Add(group);
        await _database.Context.SaveChangesAsync();

        user.AssignRole(role, null);
        group.AddMember(user, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new UserReadStore(reading);
        var response = await store.GetByIdAsync(user.Id);

        Assert.IsNotNull(response);
        Assert.AreEqual("ada@example.test", response.Email);
        Assert.AreEqual("engineer", response.Description);
        Assert.AreSequenceEqual(["oncall"], [.. response.Tags]);
        Assert.HasCount(1, response.Links);

        // Roles and groups are join tables, so they are batched fields on the schema's User type rather
        // than columns of the read model — listing users must not join twice per row to fill them.
        var roles = await store.GetRolesForUsersAsync([user.Id]);
        var groups = await store.GetGroupsForUsersAsync([user.Id]);
        Assert.AreEqual("reviewer", roles[user.Id].Single().Name);
        Assert.AreEqual("platform", groups[user.Id].Single().Name);
    }

    // Why: these permissions become JWT claims. Every role a user holds must contribute, de-duplicated —
    // a union that dropped a role would deny access the role was granted for.
    [TestMethod]
    public async Task UserReadStore_EffectivePermissions_UnionsAcrossRolesAndDeduplicates()
    {
        var user = new User("Ada", "ada@example.test");
        var reader = TestData.Role("reader", [Permission.CatalogComponentsRead]);
        var writer = TestData.Role("writer", [Permission.CatalogComponentsRead, Permission.CatalogComponentsWrite]);
        _database.Context.Users.Add(user);
        _database.Context.Roles.AddRange(reader, writer);
        await _database.Context.SaveChangesAsync();

        user.AssignRole(reader, null);
        user.AssignRole(writer, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new UserReadStore(reading);
        var permissions = await store.GetEffectivePermissionsAsync(user.Id);

        Assert.AreSequenceEqual(
            ["catalog:components:read", "catalog:components:write"], [.. permissions]);
    }

    // Why: archiving a role has to actually stop it granting. If archived roles still contributed,
    // archiving would be cosmetic and revoking access would silently not work.
    [TestMethod]
    public async Task UserReadStore_EffectivePermissions_ExcludesArchivedRoles()
    {
        var user = new User("Ada", "ada@example.test");
        var active = TestData.Role("active-role", [Permission.CatalogComponentsRead]);
        var archived = TestData.Role("archived-role", [Permission.CatalogApisWrite]);
        _database.Context.Users.Add(user);
        _database.Context.Roles.AddRange(active, archived);
        await _database.Context.SaveChangesAsync();

        user.AssignRole(active, null);
        user.AssignRole(archived, null);
        archived.Archive(null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new UserReadStore(reading);
        var permissions = await store.GetEffectivePermissionsAsync(user.Id);

        Assert.AreSequenceEqual(["catalog:components:read"], [.. permissions]);
    }

    [TestMethod]
    public async Task UserReadStore_EffectivePermissions_ForAnUnknownUser_IsEmptyRatherThanNull()
    {
        await using var reading = _database.NewContext();
        var store = new UserReadStore(reading);

        Assert.IsEmpty(await store.GetEffectivePermissionsAsync(Guid.CreateVersion7()));
    }

    // Why: this is the set ownership reach intersects against. An empty result for a user who is in
    // groups would deny them everything they own.
    [TestMethod]
    public async Task UserReadStore_GetGroupIds_ReturnsEveryGroupTheUserBelongsTo()
    {
        var user = new User("Ada", "ada@example.test");
        var first = new Group("platform");
        var second = new Group("delivery");
        _database.Context.Users.Add(user);
        _database.Context.Groups.AddRange(first, second);
        await _database.Context.SaveChangesAsync();

        first.AddMember(user, null);
        second.AddMember(user, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new UserReadStore(reading);
        var groupIds = await store.GetGroupIdsAsync(user.Id);

        Assert.AreSequenceEqual([first.Id, second.Id], [.. groupIds], SequenceOrder.InAnyOrder);
    }

    [TestMethod]
    public async Task UserReadStore_List_FiltersByGroupAndRole()
    {
        var inGroup = new User("Ada", "ada@example.test");
        var outsider = new User("Grace", "grace@example.test");
        var group = new Group("platform");
        var role = TestData.Role();
        _database.Context.Users.AddRange(inGroup, outsider);
        _database.Context.Groups.Add(group);
        _database.Context.Roles.Add(role);
        await _database.Context.SaveChangesAsync();

        group.AddMember(inGroup, null);
        outsider.AssignRole(role, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new UserReadStore(reading);

        var byGroup = await store.ListAsync(new ListUsersFilter(GroupId: group.Id), Everything);
        Assert.AreEqual(inGroup.Id, byGroup.Items.Single().Id);

        var byRole = await store.ListAsync(new ListUsersFilter(RoleId: role.Id), Everything);
        Assert.AreEqual(outsider.Id, byRole.Items.Single().Id);

        Assert.AreEqual(2, (await store.ListAsync(new ListUsersFilter(), Everything)).TotalCount);
    }

    // Why: membership is a batched field on the schema's Group type, not a column of the read model. The batch
    // must answer for several groups at once and must return an empty sequence for a group that has none — a
    // resolver cannot tell "none" from "not loaded" otherwise.
    [TestMethod]
    public async Task GroupReadStore_BatchesMembers()
    {
        var user = new User("Ada", "ada@example.test");
        var parent = new Group("engineering");
        var unrelated = new Group("delivery");
        _database.Context.Users.Add(user);
        _database.Context.Groups.AddRange(parent, unrelated);
        await _database.Context.SaveChangesAsync();

        parent.AddMember(user, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new GroupReadStore(reading);

        var model = await store.GetByIdAsync(parent.Id);
        Assert.IsNotNull(model);
        Assert.AreEqual("engineering", model.Name);

        var members = await store.GetMembersForGroupsAsync([parent.Id, unrelated.Id]);
        Assert.AreEqual("ada@example.test", members[parent.Id].Single().Email);
        Assert.IsEmpty(members[unrelated.Id]);
    }

    // Why: a page of groups showing how big each one is must be answered by counting in SQL, not by
    // loading the membership — that is the whole reason the count has a batch of its own.
    [TestMethod]
    public async Task GroupReadStore_BatchesMemberCountsAndListFiltersByMember()
    {
        var user = new User("Ada", "ada@example.test");
        var withMember = new Group("platform");
        var empty = new Group("delivery");
        _database.Context.Users.Add(user);
        _database.Context.Groups.AddRange(withMember, empty);
        await _database.Context.SaveChangesAsync();

        withMember.AddMember(user, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new GroupReadStore(reading);

        var counts = await store.GetMemberCountsForGroupsAsync([withMember.Id, empty.Id]);
        Assert.AreEqual(1, counts[withMember.Id]);
        Assert.AreEqual(0, counts[empty.Id]);

        var byMember = await store.ListAsync(new ListGroupsFilter(MemberUserId: user.Id), Everything);
        Assert.AreEqual(withMember.Id, byMember.Items.Single().Id);
    }

    [TestMethod]
    public async Task RoleReadStore_GetById_ProjectsPermissionsSorted()
    {
        var role = TestData.Role("reviewer",
            [Permission.CatalogComponentsWrite, Permission.CatalogApisRead]);
        _database.Context.Roles.Add(role);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new RoleReadStore(reading);
        var response = await store.GetByIdAsync(role.Id);

        Assert.IsNotNull(response);
        Assert.AreSequenceEqual(
            ["catalog:apis:read", "catalog:components:write"], [.. response.Permissions]);
        Assert.IsFalse(response.IsBuiltIn);
    }

    // Why: permissions are a converted column, so they arrive with the row. That is what lets one read
    // model serve both the detail and the list — a count is taken from them rather than stored beside them.
    [TestMethod]
    public async Task RoleReadStore_List_CarriesPermissionsAndFiltersByBuiltIn()
    {
        var custom = TestData.Role("reviewer", [Permission.CatalogComponentsRead]);
        _database.Context.Roles.Add(custom);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new RoleReadStore(reading);

        var all = await store.ListAsync(new ListRolesFilter(), Everything);
        Assert.HasCount(1, all.Items.Single().Permissions);

        Assert.AreEqual(0, (await store.ListAsync(new ListRolesFilter(IsBuiltIn: true), Everything)).TotalCount);
        Assert.AreEqual(1, (await store.ListAsync(new ListRolesFilter(IsBuiltIn: false), Everything)).TotalCount);
    }
}
