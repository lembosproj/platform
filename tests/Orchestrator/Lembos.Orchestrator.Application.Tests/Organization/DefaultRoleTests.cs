using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>The role a person starts with, through the handlers that create people and the directory's reconciliation.</summary>
[TestClass]
public class DefaultRoleTests
{
    private OrchestratorDatabase _database = null!;
    private Guid _actorId;

    [TestInitialize]
    public async Task Setup()
    {
        _database = new OrchestratorDatabase();
        (var actor, _) = TestData.SeedPrincipals(_database.Context);
        _actorId = actor.Id;

        foreach (var builtIn in new[] { BuiltInRoles.Viewer, BuiltInRoles.Contributor })
            _database.Context.Roles.Add(Role.CreateSeeded(builtIn.Id, builtIn.Name, builtIn.Description, builtIn.Permissions));

        await _database.Context.SaveChangesAsync();
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<Guid> InviteAsync(UserManagementConfig userManagement)
    {
        await using var writing = _database.NewContext();
        var id = await new InviteUserCommandHandler(
                new UserRepository(writing), new RoleRepository(writing), userManagement, new TestPrincipal(_actorId))
            .Handle(new InviteUserCommand("Katherine Johnson", "katherine@example.test"), CancellationToken.None);
        await writing.SaveChangesAsync();
        return id;
    }

    private async Task RegisterAsync(UserManagementConfig userManagement, Guid id, IReadOnlyList<string>? roles)
    {
        await using var writing = _database.NewContext();
        await new RegisterUserCommandHandler(
                new UserRepository(writing), new RoleRepository(writing), userManagement, new TestPrincipal(_actorId))
            .Handle(new RegisterUserCommand(id, "Grace Hopper", "grace@example.test", Roles: roles), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<string>> RolesOfAsync(Guid id)
    {
        await using var reading = _database.NewContext();
        var user = await reading.Users.Include(candidate => candidate.Roles).SingleAsync(candidate => candidate.Id == id);
        return [.. user.Roles.Select(role => role.Name).Order()];
    }

    // Why: somebody invited with no role signs in to a Portal that shows them nothing, and reads as broken rather than
    // as waiting for an administrator.
    [TestMethod]
    public async Task AnInvitation_StartsThePersonWithTheDefaultRole()
    {
        // When
        var id = await InviteAsync(new UserManagementConfig());

        // Then
        Assert.AreSequenceEqual([BuiltInRoles.ViewerName], await RolesOfAsync(id));
    }

    [TestMethod]
    public async Task NoDefaultRole_StartsThePersonWithNone()
    {
        // When
        var id = await InviteAsync(new UserManagementConfig { DefaultRole = UserManagementConfig.NoRole });

        // Then
        Assert.IsEmpty(await RolesOfAsync(id));
    }

    // Why: where the directory owns roles, its answer is exact — and an empty one used to be ignored, so somebody unbound
    // from every group kept the roles the last binding gave them.
    [TestMethod]
    public async Task WhereTheDirectoryOwnsRoles_SomebodyBoundToNothing_FallsBackToTheDefaultRole()
    {
        // Given
        var owned = new UserManagementConfig { DirectoryOwnsRoles = true };
        var id = Guid.NewGuid();
        await RegisterAsync(owned, id, [BuiltInRoles.ContributorName]);

        // When
        await RegisterAsync(owned, id, []);

        // Then
        Assert.AreSequenceEqual([BuiltInRoles.ViewerName], await RolesOfAsync(id));
    }

    [TestMethod]
    public async Task WhereTheDirectoryOwnsRoles_MembershipConfersTheDefaultRoleBesideTheBindings()
    {
        // When
        var id = Guid.NewGuid();
        await RegisterAsync(new UserManagementConfig { DirectoryOwnsRoles = true }, id, [BuiltInRoles.ContributorName]);

        // Then
        Assert.AreSequenceEqual([BuiltInRoles.ContributorName, BuiltInRoles.ViewerName], await RolesOfAsync(id));
    }

    // Why: an arrival at sign-in is registered with no roles while a read of the directory may already have conferred
    // some; treating its silence as "none" would strip them until the next read.
    [TestMethod]
    public async Task ARegistrationThatDoesNotSpeakForRoles_LeavesThoseAlreadyHeld()
    {
        // Given
        var owned = new UserManagementConfig { DirectoryOwnsRoles = true };
        var id = Guid.NewGuid();
        await RegisterAsync(owned, id, [BuiltInRoles.ContributorName]);

        // When
        await RegisterAsync(owned, id, roles: null);

        // Then
        Assert.AreSequenceEqual([BuiltInRoles.ContributorName, BuiltInRoles.ViewerName], await RolesOfAsync(id));
    }

    // Why: without bindings roles are the administrators', and a read of the directory that confers nothing must not
    // undo what they assigned — the default role is a starting point, given once.
    [TestMethod]
    public async Task WhereRolesAreTheAdministrators_AReadConferringNothing_LeavesThemAlone()
    {
        // Given
        var managed = new UserManagementConfig();
        var id = Guid.NewGuid();
        await RegisterAsync(managed, id, roles: null);
        await using (var writing = _database.NewContext())
        {
            var user = await writing.Users.Include(candidate => candidate.Roles).SingleAsync(candidate => candidate.Id == id);
            user.RemoveRole(BuiltInRoles.ViewerId, _actorId);
            user.AssignRole(await writing.Roles.SingleAsync(role => role.Id == BuiltInRoles.ContributorId), _actorId);
            await writing.SaveChangesAsync();
        }

        // When
        await RegisterAsync(managed, id, []);

        // Then
        Assert.AreSequenceEqual([BuiltInRoles.ContributorName], await RolesOfAsync(id));
    }
}
