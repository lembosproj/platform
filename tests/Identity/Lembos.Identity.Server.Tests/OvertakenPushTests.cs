using Lembos.Core.Authorization;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// A push that read an older concurrency token of a person than the account has already taken changes nothing (ADR007).
/// </summary>
/// <remarks>
/// Syncs for one person can overlap: a trigger orders when they start, not when they finish. So one that read a person
/// still here can push after one that read them gone, and without this the later write — not the later read — would
/// decide what Identity holds.
/// </remarks>
[TestClass]
public class OvertakenPushTests
{
    private SqliteConnection _connection = null!;

    [TestInitialize]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        using var context = NewContext();
        context.Database.EnsureCreated();
    }

    [TestCleanup]
    public void Teardown() => _connection.Dispose();

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection));
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>();

        return services.BuildServiceProvider();
    }

    private async Task<Guid> SeedAsync(UserStatus status, long? syncedConcurrencyToken)
    {
        await using var context = NewContext();

        var account = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            DisplayName = "Ada Lovelace",
            UserName = "ada@lembos.test",
            NormalizedUserName = "ADA@LEMBOS.TEST",
            Email = "ada@lembos.test",
            NormalizedEmail = "ADA@LEMBOS.TEST",
            EmailConfirmed = true,
            Status = status,
            Type = AccountType.Human,
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
            SyncedConcurrencyToken = syncedConcurrencyToken
        };

        context.Users.Add(account);
        await context.SaveChangesAsync();

        return account.Id;
    }

    private async Task<ApplicationUser> AccountAsync(Guid id)
    {
        await using var context = NewContext();
        return await context.Users.SingleAsync(user => user.Id == id);
    }

    private async Task<IResult> RestoreAsync(Guid id, long? concurrencyToken)
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();

        return await AdminEndpoints.RestoreAsync(
            id,
            concurrencyToken,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);
    }

    private async Task<IResult> ReplaceRolesAsync(Guid id, long? concurrencyToken, params AdminEndpoints.RoleDescriptor[] roles)
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();

        return await AdminEndpoints.ReplaceRolesAsync(
            id,
            new AdminEndpoints.ReplaceRolesRequest(roles),
            concurrencyToken,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);
    }

    // Why: the leaver who could sign in again. A sync that read them before they left pushed "restore" after the one
    // that archived them, and the account stayed open until something else about them changed.
    [TestMethod]
    public async Task ARestoreReadBeforeTheArchive_LeavesTheAccountArchived()
    {
        // Given
        var id = await SeedAsync(UserStatus.Disabled, syncedConcurrencyToken: 6);

        // When
        var result = await RestoreAsync(id, concurrencyToken: 5);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);
        var account = await AccountAsync(id);
        Assert.AreEqual(UserStatus.Disabled, account.Status);
        Assert.AreEqual(6, account.SyncedConcurrencyToken);
    }

    [TestMethod]
    public async Task ARestoreReadAfterTheArchive_ReopensTheAccount_AndIsTaken()
    {
        // Given
        var id = await SeedAsync(UserStatus.Disabled, syncedConcurrencyToken: 6);

        // When
        await RestoreAsync(id, concurrencyToken: 7);

        // Then
        var account = await AccountAsync(id);
        Assert.AreEqual(UserStatus.Active, account.Status);
        Assert.AreEqual(7, account.SyncedConcurrencyToken);
    }

    // Why: a rejoiner's restore can find the account already open and change nothing. Had it left the token behind,
    // the archive from their departure — read between the two — would still close it on arrival.
    [TestMethod]
    public async Task APushThatChangesNothing_StillTakesItsNewerConcurrencyToken()
    {
        // Given
        var id = await SeedAsync(UserStatus.Active, syncedConcurrencyToken: 5);

        // When
        await RestoreAsync(id, concurrencyToken: 7);

        // Then
        Assert.AreEqual(7, (await AccountAsync(id)).SyncedConcurrencyToken);
    }

    // Why: a push carries the roles as they were defined when it read the person. Applied when overtaken, it would put
    // back a membership a newer push removed, and re-scope the role to what it granted then.
    [TestMethod]
    public async Task AnOvertakenRolePush_ChangesNeitherTheMembershipNorTheRole()
    {
        // Given
        var id = await SeedAsync(UserStatus.Active, syncedConcurrencyToken: 8);
        var role = new AdminEndpoints.RoleDescriptor(Guid.CreateVersion7(), "release-readers", [PermissionNames.DeliveryReleasesRead]);

        // When
        var result = await ReplaceRolesAsync(id, concurrencyToken: 7, role);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);
        await using var context = NewContext();
        Assert.AreEqual(0, await context.UserRoles.CountAsync(membership => membership.UserId == id));
        Assert.IsFalse(await context.Roles.AnyAsync(stored => stored.Id == role.Id));
    }

    [TestMethod]
    public async Task ANewerRolePush_IsAppliedAndTaken()
    {
        // Given
        var id = await SeedAsync(UserStatus.Active, syncedConcurrencyToken: 8);
        var role = new AdminEndpoints.RoleDescriptor(Guid.CreateVersion7(), "release-readers", [PermissionNames.DeliveryReleasesRead]);

        // When
        await ReplaceRolesAsync(id, concurrencyToken: 9, role);

        // Then
        await using var context = NewContext();
        Assert.AreEqual(1, await context.UserRoles.CountAsync(membership => membership.UserId == id));
        Assert.AreEqual(9, (await AccountAsync(id)).SyncedConcurrencyToken);
    }

    // Why: the management surface's other callers say what they mean now rather than what they read, so nothing they
    // send is compared — and nothing they send moves the token a sync is compared against.
    [TestMethod]
    public async Task APushWithNoConcurrencyToken_IsAppliedAndLeavesTheTokenAlone()
    {
        // Given
        var id = await SeedAsync(UserStatus.Disabled, syncedConcurrencyToken: 9);

        // When
        await RestoreAsync(id, concurrencyToken: null);

        // Then
        var account = await AccountAsync(id);
        Assert.AreEqual(UserStatus.Active, account.Status);
        Assert.AreEqual(9, account.SyncedConcurrencyToken);
    }
}
