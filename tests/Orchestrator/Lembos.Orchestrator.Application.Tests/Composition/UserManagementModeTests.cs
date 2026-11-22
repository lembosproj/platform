using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Composition;

/// <summary>
/// What the Orchestrator refuses when an external directory owns its people.
/// </summary>
/// <remarks>
/// The failure these prevent is not a security hole — it is worse to diagnose. An accepted edit commits,
/// looks correct, survives a page refresh, and is then overwritten by the directory's value up to fifteen
/// minutes later. The user reports that the platform "keeps undoing my change", and nothing in the audit
/// trail contradicts them, because both writes are legitimate.
/// <para>
/// Dispatched through the real pipeline rather than asserted on the behavior directly: the point is that the
/// refusal happens for every caller of these commands, in the order the pipeline declares, and a unit test on
/// the behavior in isolation would prove only that the class works when someone remembers to use it.
/// </para>
/// </remarks>
[TestClass]
public class UserManagementModeTests
{
    private OrchestratorServices _services = null!;

    [TestCleanup]
    public void Cleanup() => _services?.Dispose();

    private OrchestratorServices Composed(UserManagementMode mode, bool directoryOwnsRoles = false)
    {
        _services = new OrchestratorServices(mode, directoryOwnsRoles);

        var (actor, owner) = TestData.SeedPrincipals(_services.Context);

        // Deliberately over-permissioned — an administrator's and the synchronizer's at once. These refusals are about
        // authority, not permission, so the test has to show that holding the permission does not help.
        _services.Principal.As(actor.Id).WithPermissions(
            Permission.OrganizationUsersInvite, Permission.OrganizationUsersManage, Permission.Internal.Directory.People);

        return _services;
    }

    // Why: membership of the directory *is* the invitation. An invited user the directory does not list
    // would sit in Invited forever with no account to accept with — and the first sync would then read them
    // as a leaver and archive them. Accepting the command creates a user whose only future is to be deleted
    // by a scheduled job.
    [TestMethod]
    public async Task InvitingIsRefusedWhenTheDirectoryDecidesMembership()
    {
        var services = Composed(UserManagementMode.DirectorySourced);

        var refusal = await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => services.SendAsync<InviteUserCommand, Guid>(
                new InviteUserCommand("Ada Lovelace", "ada@directory.test")));

        Assert.Contains("external directory", refusal.Message);

        Assert.IsFalse(
            await services.Context.Users.AnyAsync(
                user => user.Email == "ada@directory.test", TestContext.CancellationToken),
            "The command was refused and still wrote a user.");
    }

    // Why: the two fields the directory is authoritative for. This is the pair the user's constraint names —
    // Identity holds only username and email, the Orchestrator holds them, and in directory mode neither of
    // them owns the value.
    [TestMethod]
    public async Task NameAndEmailAreRefusedWhenTheDirectoryOwnsThem()
    {
        var services = Composed(UserManagementMode.DirectorySourced);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => services.SendAsync<UpdateUserNameCommand, Guid>(
                new UpdateUserNameCommand(Guid.CreateVersion7(), "Ada L.")));

        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => services.SendAsync<ChangeUserEmailCommand, Guid>(
                new ChangeUserEmailCommand(Guid.CreateVersion7(), "ada@elsewhere.test")));
    }

    // Why: the refusal must be narrow. Registering is how the Worker onboards somebody, and archiving
    // is how it retires them — if the mode guard caught those, turning it on would break the very flow it
    // exists to protect, and the platform would onboard nobody at all.
    [TestMethod]
    public async Task TheSyncsOwnCommandsAreNotRefused()
    {
        var services = Composed(UserManagementMode.DirectorySourced);

        var id = Guid.CreateVersion7();

        var registered = await services.SendAsync<RegisterUserCommand, Guid>(
            new RegisterUserCommand(id, "Ada Lovelace", "ada@directory.test"));

        Assert.AreEqual(id, registered);

        await services.SendAsync<RecordDirectoryDepartureCommand, Guid>(new RecordDirectoryDepartureCommand(id));

        var user = await services.Context.Users.SingleAsync(
            candidate => candidate.Id == id, TestContext.CancellationToken);

        Assert.AreEqual("Archived", user.Status.ToString());
    }

    // Why: roles are the one directory-owned field a platform can decline to hand over, so the refusal has to
    // follow the binding rather than the mode. An installation that takes its people from a directory and
    // decides for itself what they may do is ordinary — and refusing here would leave it unable to assign a
    // role at all, since nothing would confer one either.
    [TestMethod]
    public async Task RolesStayThePlatformsOwnUntilSomethingBindsThem()
    {
        var services = Composed(UserManagementMode.DirectorySourced, directoryOwnsRoles: false);

        var id = await services.SendAsync<RegisterUserCommand, Guid>(
            new RegisterUserCommand(Guid.CreateVersion7(), "Ada Lovelace", "ada@directory.test"));

        var role = TestData.Role("reviewer", [Permission.CatalogComponentsRead]);
        services.Context.Roles.Add(role);
        await services.Context.SaveChangesAsync(TestContext.CancellationToken);

        await services.SendAsync<AssignRoleToUserCommand, Guid>(new AssignRoleToUserCommand(id, role.Id));

        var user = await services.Context.Users
            .Include(candidate => candidate.Roles)
            .SingleAsync(candidate => candidate.Id == id, TestContext.CancellationToken);

        Assert.HasCount(1, user.Roles);
    }

    // Why: once a group confers a role, a role granted here is one the next sync takes away again — and a
    // change that commits, looks correct and is quietly undone later is the exact failure this whole guard
    // exists to prevent. Refused rather than reverted.
    [TestMethod]
    public async Task RoleChangesAreRefusedOnceTheDirectoryConfersThem()
    {
        var services = Composed(UserManagementMode.DirectorySourced, directoryOwnsRoles: true);

        var id = await services.SendAsync<RegisterUserCommand, Guid>(
            new RegisterUserCommand(Guid.CreateVersion7(), "Ada Lovelace", "ada@directory.test"));

        var role = TestData.Role("reviewer", [Permission.CatalogComponentsRead]);
        services.Context.Roles.Add(role);
        await services.Context.SaveChangesAsync(TestContext.CancellationToken);

        var refused = await Assert.ThrowsExactlyAsync<ForbiddenException>(() =>
            services.SendAsync<AssignRoleToUserCommand, Guid>(new AssignRoleToUserCommand(id, role.Id)));

        Assert.Contains("roles", refused.Message);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(() =>
            services.SendAsync<RemoveRoleFromUserCommand, Guid>(new RemoveRoleFromUserCommand(id, role.Id)));
    }

    // Why: the sync's own path must stay open in exactly the mode that closes the others, roles included —
    // it is the thing conferring them. A guard that caught this would confer nothing and refuse everything.
    [TestMethod]
    public async Task TheSyncConfersAndWithdrawsRolesEvenWhenTheyAreDirectoryOwned()
    {
        var services = Composed(UserManagementMode.DirectorySourced, directoryOwnsRoles: true);

        var administrator = TestData.Role(BuiltInRoles.AdministratorName, [Permission.OrganizationUsersManage]);
        var contributor = TestData.Role(BuiltInRoles.ContributorName, [Permission.CatalogComponentsWrite]);
        services.Context.Roles.AddRange(administrator, contributor);
        await services.Context.SaveChangesAsync(TestContext.CancellationToken);

        var id = Guid.CreateVersion7();

        await services.SendAsync<RegisterUserCommand, Guid>(new RegisterUserCommand(
            id, "Ada Lovelace", "ada@directory.test", Roles: [BuiltInRoles.AdministratorName]));

        // The same person, a run later, in a different team. The set is authoritative, so the role they no
        // longer hold has to go rather than accumulate.
        await services.SendAsync<RegisterUserCommand, Guid>(new RegisterUserCommand(
            id, "Ada Lovelace", "ada@directory.test", Roles: [BuiltInRoles.ContributorName]));

        var user = await services.Context.Users
            .Include(candidate => candidate.Roles)
            .SingleAsync(candidate => candidate.Id == id, TestContext.CancellationToken);

        Assert.HasCount(1, user.Roles);
        Assert.AreEqual(BuiltInRoles.ContributorName, user.Roles.Single().Name);
    }

    // Why: the enrichment is the point of reading a directory over GraphQL at all — a real name and a link
    // back to the person, brought up to date on a record that already existed.
    [TestMethod]
    public async Task TheSyncBringsAnExistingRecordUpToDate()
    {
        var services = Composed(UserManagementMode.DirectorySourced);

        var id = Guid.CreateVersion7();

        await services.SendAsync<RegisterUserCommand, Guid>(
            new RegisterUserCommand(id, "ada", "42+ada@users.noreply.github.com"));

        await services.SendAsync<RegisterUserCommand, Guid>(new RegisterUserCommand(
            id,
            "Ada Lovelace",
            "ada@acme.test",
            AvatarUrl: "https://avatars.test/ada.png",
            ProfileUrl: "https://github.test/ada"));

        var user = await services.Context.Users.SingleAsync(
            candidate => candidate.Id == id, TestContext.CancellationToken);

        Assert.AreEqual("Ada Lovelace", user.Name);
        Assert.AreEqual("ada@acme.test", user.Email);
        Assert.AreSequenceEqual(
            ["https://github.test/ada", "https://avatars.test/ada.png"], [.. user.Links.Select(link => link.Url)], SequenceOrder.InAnyOrder);
    }

    // Why: the other half of a modal setting is that the default mode is unaffected. A guard that refused in
    // both modes would be indistinguishable from deleting the feature, and the platform has to keep working
    // for deployments that have no directory at all.
    [TestMethod]
    public async Task SelfManagedStillInvitesAndEdits()
    {
        var services = Composed(UserManagementMode.SelfManaged);

        var id = await services.SendAsync<InviteUserCommand, Guid>(
            new InviteUserCommand("Ada Lovelace", "ada@lembos.test"));

        await services.SendAsync<UpdateUserNameCommand, Guid>(new UpdateUserNameCommand(id, "Ada L."));
        await services.SendAsync<ChangeUserEmailCommand, Guid>(
            new ChangeUserEmailCommand(id, "ada.l@lembos.test"));

        var user = await services.Context.Users.SingleAsync(
            candidate => candidate.Id == id, TestContext.CancellationToken);

        Assert.AreEqual("Ada L.", user.Name);
        Assert.AreEqual("ada.l@lembos.test", user.Email);
    }

    public TestContext TestContext { get; set; } = null!;
}
