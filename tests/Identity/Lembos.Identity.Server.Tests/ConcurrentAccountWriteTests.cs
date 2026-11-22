using Lembos.Core.Authorization;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Two requests writing one account at the same moment — what at-least-once syncs send whenever an event and a
/// retry, or two events, reach the same person together.
/// </summary>
/// <remarks>
/// Against a real relational store, because the race is the concurrency stamp's: the rival saves between the
/// endpoint reading the account and saving it, which is the window a 409 came out of.
/// </remarks>
[TestClass]
public class ConcurrentAccountWriteTests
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

    /// <summary>
    /// The services an endpoint is handed, over a context on which <paramref name="rival"/> saves the account once —
    /// just before the endpoint's first save of it.
    /// </summary>
    private ServiceProvider Services(Func<ApplicationDbContext, Task> rival)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseSqlite(_connection).AddInterceptors(new RacedOnce(() => RunRivalAsync(rival))));
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>();

        return services.BuildServiceProvider();
    }

    /// <summary>The other request: its own context, its own save, and a new stamp as UserManager would write.</summary>
    private async Task RunRivalAsync(Func<ApplicationDbContext, Task> rival)
    {
        await using var context = NewContext();
        await rival(context);
        (await context.Users.SingleAsync()).ConcurrencyStamp = Guid.NewGuid().ToString();
        await context.SaveChangesAsync();
    }

    private async Task<Guid> SeedAsync(UserStatus status)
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
            ConcurrencyStamp = Guid.NewGuid().ToString()
        };

        context.Users.Add(account);
        await context.SaveChangesAsync();

        return account.Id;
    }

    // Why: the integration failure this fixes. Two syncs restored one account at once; the second lost the save on
    // the concurrency stamp and answered 409 — a refusal, to a workflow whose question was only "is this account
    // usable", for an account that was.
    [TestMethod]
    public async Task ARestoreThatLosesTheRaceToAnotherRestore_ReportsTheAccountRestored()
    {
        // Given
        var id = await SeedAsync(UserStatus.Disabled);
        await using var services = Services(async rival =>
            (await rival.Users.SingleAsync()).Status = UserStatus.Active);
        await using var scope = services.CreateAsyncScope();

        // When
        var result = await AdminEndpoints.RestoreAsync(
            id,
            concurrencyToken: null,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);

        await using var verify = NewContext();
        Assert.AreEqual(UserStatus.Active, (await verify.Users.SingleAsync()).Status);
    }

    // Why: a person's profile sync restores whoever is not archived, and it reaches Identity as soon as provisioning
    // does. Restoring an account still Invited made it Active between its creation and its invitation, which then went
    // unsent — every person the sample organisation invites, on every fresh install.
    [TestMethod]
    public async Task ARestoreOfAnAccountStillInvited_LeavesItInvited()
    {
        // Given
        var id = await SeedAsync(UserStatus.Invited);
        await using var services = Services(_ => Task.CompletedTask);
        await using var scope = services.CreateAsyncScope();

        // When
        var result = await AdminEndpoints.RestoreAsync(
            id,
            concurrencyToken: null,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);

        await using var verify = NewContext();
        Assert.AreEqual(UserStatus.Invited, (await verify.Users.SingleAsync()).Status);
    }

    // Why: the retry starts from what is stored, not from what the losing attempt staged. A role grant fails together
    // with the save that would have carried it; left in the tracker, the next try added the same row twice and threw.
    [TestMethod]
    public async Task ARoleChangeThatLosesTheRace_IsAppliedOnceFromAFreshRead()
    {
        // Given
        var id = await SeedAsync(UserStatus.Active);
        await using var services = Services(async rival =>
            (await rival.Users.SingleAsync()).DisplayName = "Ada King");
        await using var scope = services.CreateAsyncScope();

        var role = new AdminEndpoints.RoleDescriptor(
            Guid.CreateVersion7(), "release-readers", [PermissionNames.DeliveryReleasesRead]);

        // When
        var result = await AdminEndpoints.ReplaceRolesAsync(
            id,
            new AdminEndpoints.ReplaceRolesRequest([role]),
            concurrencyToken: null,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);

        await using var verify = NewContext();
        Assert.AreEqual(1, await verify.UserRoles.CountAsync(membership => membership.UserId == id));
        Assert.AreEqual("Ada King", (await verify.Users.SingleAsync()).DisplayName, "the rival's write is kept");
    }

    // Why: the same race, met on the membership row rather than the stamp. The grant is written ahead of the account in
    // one save, so the second request's insert failed on the row's key before the stamp was compared — an unhandled
    // error, answered 405 by the error page, which the Identity sync took as final and gave up on.
    [TestMethod]
    public async Task ARoleARivalGrantedFirst_IsFoundHeldOnAFreshRead()
    {
        // Given
        var id = await SeedAsync(UserStatus.Active);
        var role = new AdminEndpoints.RoleDescriptor(
            Guid.CreateVersion7(), "release-readers", [PermissionNames.DeliveryReleasesRead]);

        await using var services = Services(async rival =>
            rival.UserRoles.Add(new IdentityUserRole<Guid> { UserId = id, RoleId = role.Id }));
        await using var scope = services.CreateAsyncScope();

        // When
        var result = await AdminEndpoints.ReplaceRolesAsync(
            id,
            new AdminEndpoints.ReplaceRolesRequest([role]),
            concurrencyToken: null,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);

        await using var verify = NewContext();
        Assert.AreEqual(1, await verify.UserRoles.CountAsync(membership => membership.UserId == id));
    }

    // Why: the race met on UserManager's own check. A rival granted the role after this request read the account's
    // roles but before AddToRolesAsync asked IsInRole, which answered "User already in role" as a failed result rather
    // than an exception. Answered 409, the Identity sync's role push failed on a role the person already held.
    [TestMethod]
    public async Task ARoleARivalGrantedBetweenTheReadAndTheCheck_IsFoundHeldOnAFreshRead()
    {
        // Given
        var id = await SeedAsync(UserStatus.Active);
        var role = new AdminEndpoints.RoleDescriptor(
            Guid.CreateVersion7(), "release-readers", [PermissionNames.DeliveryReleasesRead]);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection).AddInterceptors(
            new RacedBeforeTheRoleCheck(() => RunRivalAsync(async rival =>
                rival.UserRoles.Add(new IdentityUserRole<Guid> { UserId = id, RoleId = role.Id })))));
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        // When
        var result = await AdminEndpoints.ReplaceRolesAsync(
            id,
            new AdminEndpoints.ReplaceRolesRequest([role]),
            concurrencyToken: null,
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);

        await using var verify = NewContext();
        Assert.AreEqual(1, await verify.UserRoles.CountAsync(membership => membership.UserId == id));
    }

    /// <summary>
    /// Lets <paramref name="rival"/> save once, just before the second read of an account's role memberships: the first
    /// is the endpoint reading what the account holds, the second is UserManager checking IsInRole before it grants.
    /// </summary>
    private sealed class RacedBeforeTheRoleCheck(Func<Task> rival) : DbCommandInterceptor
    {
        private int _membershipReads;

        public override async ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("AspNetUserRoles", StringComparison.Ordinal) && ++_membershipReads == 2)
                await rival();

            return result;
        }
    }

    /// <summary>Lets <paramref name="rival"/> save once, the first time this context is about to save an account.</summary>
    private sealed class RacedOnce(Func<Task> rival) : SaveChangesInterceptor
    {
        private bool _raced;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var savingAnAccount = eventData.Context!.ChangeTracker
                .Entries<ApplicationUser>()
                .Any(entry => entry.State == EntityState.Modified);

            if (!_raced && savingAnAccount)
            {
                _raced = true;
                await rival();
            }

            return result;
        }
    }
}
