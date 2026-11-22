using Lembos.Core.Authorization;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// An invitation link stays good through the syncs that follow it, a change to the roles included; once the account is
/// in use, a real change to what it may do voids what was signed before it.
/// </summary>
[TestClass]
public class InvitationTokenTests
{
    private static readonly AdminEndpoints.RoleDescriptor Readers =
        new(Guid.CreateVersion7(), "release-readers", [PermissionNames.DeliveryReleasesRead]);

    private static readonly AdminEndpoints.RoleDescriptor Writers =
        new(Guid.CreateVersion7(), "release-writers", [PermissionNames.DeliveryReleasesWrite]);

    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection));
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        _services = services.BuildServiceProvider();

        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
    }

    [TestCleanup]
    public async Task Teardown()
    {
        await _services.DisposeAsync();
        _connection.Dispose();
    }

    /// <summary>An invited account holding <paramref name="roles"/>, and the invitation sent after them.</summary>
    private async Task<(Guid Id, string Token)> InviteAsync(params AdminEndpoints.RoleDescriptor[] roles)
    {
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var account = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            DisplayName = "Mei Chen",
            UserName = "mei@lembos.test",
            Email = "mei@lembos.test",
            Status = UserStatus.Invited,
            Type = AccountType.Human
        };
        await users.CreateAsync(account);

        await ReplaceRolesAsync(account.Id, roles);

        // Read again, as the invitation endpoint does: signed with the stamp the roles left, not the one it was created with.
        await using var sending = _services.CreateAsyncScope();
        var invitations = sending.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var invited = await invitations.FindByIdAsync(account.Id.ToString());

        return (account.Id, await invitations.GenerateEmailConfirmationTokenAsync(invited!));
    }

    private async Task<IResult> ReplaceRolesAsync(Guid id, params AdminEndpoints.RoleDescriptor[] roles)
    {
        await using var scope = _services.CreateAsyncScope();

        return await AdminEndpoints.ReplaceRolesAsync(
            id,
            new AdminEndpoints.ReplaceRolesRequest(roles),
            concurrencyToken: null,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);
    }

    private async Task<bool> AcceptsAsync(Guid id, string token)
    {
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = await users.FindByIdAsync(id.ToString());

        return await users.VerifyUserTokenAsync(
            account!, users.Options.Tokens.EmailConfirmationTokenProvider, UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, token);
    }

    // Why: a person is invited and, in the same breath, added to a group or given a role — each a sync that pushes their
    // roles again after the invitation went out. Restamping an account whose roles had not moved voided the link, and
    // the person got "invalid invite link" from an invitation minutes old.
    [TestMethod]
    public async Task TheSameRolesPushedAgain_LeaveTheInvitationGood()
    {
        // Given
        var (id, token) = await InviteAsync(Readers);

        // When
        await ReplaceRolesAsync(id, Readers);

        // Then
        Assert.IsTrue(await AcceptsAsync(id, token));
    }

    // Why: an invited person given another role before accepting — the default swapped for the one they need — was left
    // with a link that answered "invalid". The account has signed in nowhere, so a new stamp protected nothing.
    [TestMethod]
    public async Task ARealRoleChange_LeavesTheInvitationGood()
    {
        // Given
        var (id, token) = await InviteAsync(Readers);

        // When
        await ReplaceRolesAsync(id, Readers, Writers);

        // Then
        Assert.IsTrue(await AcceptsAsync(id, token));
    }

    // Why: the other half. Once the account is in use, a role that really changed is a change to what it may do, and
    // anything signed before it — sessions, links — is stale about that.
    [TestMethod]
    public async Task ARealRoleChange_OnceAccepted_VoidsWhatWasSignedBeforeIt()
    {
        // Given
        var (id, _) = await InviteAsync(Readers);
        var token = await AcceptAsync(id);

        // When
        await ReplaceRolesAsync(id, Readers, Writers);

        // Then
        Assert.IsFalse(await AcceptsAsync(id, token));
    }

    /// <summary>Makes the account active, as accepting does, and signs a token with the stamp it has then.</summary>
    private async Task<string> AcceptAsync(Guid id)
    {
        await using var scope = _services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = await users.FindByIdAsync(id.ToString());

        account!.Status = UserStatus.Active;
        await users.UpdateAsync(account);

        return await users.GenerateEmailConfirmationTokenAsync(account);
    }
}
