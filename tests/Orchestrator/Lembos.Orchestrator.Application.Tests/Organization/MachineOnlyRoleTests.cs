using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>
/// The Orchestrator's half of "no person holds an internal permission" (ADR006): the paths by which a person could
/// come to hold a role that grants one, through its handlers.
/// </summary>
[TestClass]
public class MachineOnlyRoleTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<Guid> SeedRoleAsync(Role role)
    {
        _database.Context.Roles.Add(role);
        await _database.Context.SaveChangesAsync();
        return role.Id;
    }

    // Why: a role somebody builds draws on the public catalog. One granting an internal permission could be given to
    // nobody — no person, and no service account but the platform's own — yet would read as a grant somebody made.
    [TestMethod]
    public async Task CreatingARole_WithAnInternalPermission_IsRefused()
    {
        // Given
        var (actor, _) = TestData.SeedPrincipals(_database.Context);
        await _database.Context.SaveChangesAsync();

        // When
        await using var writing = _database.NewContext();
        var create = async () => await new CreateRoleCommandHandler(new RoleRepository(writing), new TestPrincipal(actor.Id))
            .Handle(new CreateRoleCommand("Operators",
                    Permissions: [PermissionNames.AutomationWorkflowsRead, InternalPermissionNames.Execution.TargetSessions]),
                CancellationToken.None);

        // Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(create);
        Assert.Contains("internal:execution:target-sessions", refused.Message);
    }

    // Why: the same refusal through one grant, which a role already in use would otherwise take silently and hand
    // every holder a usable secret.
    [TestMethod]
    public async Task AddingAnInternalPermission_ToARole_IsRefused()
    {
        // Given
        var (actor, _) = TestData.SeedPrincipals(_database.Context);
        var roleId = await SeedRoleAsync(new Role("Operators", permissions: [Permission.AutomationWorkflowsRead]));

        // When
        await using var writing = _database.NewContext();
        var add = async () => await new AddRolePermissionCommandHandler(new RoleRepository(writing), new TestPrincipal(actor.Id))
            .Handle(new AddRolePermissionCommand(roleId, InternalPermissionNames.Execution.TargetSessions),
                CancellationToken.None);

        // Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(add);
        Assert.Contains("internal to the platform", refused.Message);
    }

    // Why: the same hole through the editor's own command, which sends the whole set rather than one grant.
    [TestMethod]
    public async Task ReplacingPermissions_WithAnInternalOne_IsRefused()
    {
        // Given
        var (actor, _) = TestData.SeedPrincipals(_database.Context);
        var roleId = await SeedRoleAsync(new Role("Operators", permissions: [Permission.AutomationWorkflowsRead]));

        // When
        await using var writing = _database.NewContext();
        var replace = async () => await new ReplaceRolePermissionsCommandHandler(
                new RoleRepository(writing), new TestPrincipal(actor.Id))
            .Handle(new ReplaceRolePermissionsCommand(roleId,
                    [PermissionNames.AutomationWorkflowsRead, InternalPermissionNames.Execution.SourceCredentials]),
                CancellationToken.None);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(replace);
    }

    // Why: the API path an administrator takes. It must refuse with a message they can read, rather than
    // record an assignment Identity would then quietly withhold.
    [TestMethod]
    public async Task AssigningAMachineOnlyRole_ToAPerson_IsRefused()
    {
        // Given
        var (actor, _) = TestData.SeedPrincipals(_database.Context);
        var executor = BuiltInRoles.Executor;
        var roleId = await SeedRoleAsync(
            Role.CreateSeeded(executor.Id, executor.Name, executor.Description, executor.Permissions));

        // When
        await using var writing = _database.NewContext();
        var assign = async () => await new AssignRoleToUserCommandHandler(
                new UserRepository(writing), new RoleRepository(writing), new TestPrincipal(actor.Id))
            .Handle(new AssignRoleToUserCommand(actor.Id, roleId), CancellationToken.None);

        // Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(assign);
        Assert.Contains("Executor", refused.Message);
    }

    // Why: the directory path. Refusing would stop the whole group being onboarded over one bad binding, so
    // the role is skipped and the person gets the rest.
    [TestMethod]
    public async Task RegisteringAPerson_WithAMachineOnlyRoleConferred_SkipsIt()
    {
        // Given
        var (actor, _) = TestData.SeedPrincipals(_database.Context);
        foreach (var builtIn in new[] { BuiltInRoles.Contributor, BuiltInRoles.Executor })
            await SeedRoleAsync(Role.CreateSeeded(builtIn.Id, builtIn.Name, builtIn.Description, builtIn.Permissions));
        var personId = Guid.NewGuid();

        // When
        await using (var writing = _database.NewContext())
        {
            await new RegisterUserCommandHandler(
                    new UserRepository(writing), new RoleRepository(writing), new UserManagementConfig(),
                    new TestPrincipal(actor.Id))
                .Handle(new RegisterUserCommand(personId, "Grace Hopper", "grace@example.test",
                        Roles: [BuiltInRoles.ContributorName, BuiltInRoles.ExecutorName]),
                    CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var person = await reading.Users.Include(user => user.Roles).SingleAsync(user => user.Id == personId);
        Assert.AreSequenceEqual(
            [BuiltInRoles.ContributorName], [.. person.Roles.Select(role => role.Name)]);
    }
}
