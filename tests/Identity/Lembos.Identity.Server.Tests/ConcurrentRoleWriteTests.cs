using Lembos.Core.Authorization;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Two syncs writing one role at the same moment — a re-scope delivered twice, or two runs creating a role the
/// Orchestrator has just made.
/// </summary>
/// <remarks>
/// Against a real relational store, because both races are the database's to decide: the role's concurrency stamp,
/// and the uniqueness of its id. The rival saves between the sync reading the role and writing it.
/// </remarks>
[TestClass]
public class ConcurrentRoleWriteTests
{
    private static readonly Guid RoleId = Guid.CreateVersion7();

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
    /// The services the sync is handed, over a context on which <paramref name="rival"/> runs once — just before the
    /// sync's first save of the role.
    /// </summary>
    private ServiceProvider Services(Func<ApplicationDbContext, Task> rival)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseSqlite(_connection).AddInterceptors(new RacedOnce(async () =>
            {
                await using var context = NewContext();
                await rival(context);
                await context.SaveChangesAsync();
            })));
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>();

        return services.BuildServiceProvider();
    }

    private static IdentityRole<Guid> Role() => new()
    {
        Id = RoleId,
        Name = "release-readers",
        NormalizedName = "RELEASE-READERS",
        ConcurrencyStamp = Guid.NewGuid().ToString()
    };

    private static IdentityRoleClaim<Guid> Grants(string permission) =>
        new() { RoleId = RoleId, ClaimType = LembosClaims.Permission, ClaimValue = permission };

    private static async Task<IResult> SyncAsync(ServiceProvider services, params string[] permissions)
    {
        await using var scope = services.CreateAsyncScope();

        return await AdminEndpoints.SyncRoleAsync(
            RoleId,
            new AdminEndpoints.RoleDescriptor(RoleId, "release-readers", permissions),
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            NullLogger<ApplicationUser>.Instance);
    }

    private async Task<string[]> PermissionsAsync()
    {
        await using var verify = NewContext();

        return await verify.RoleClaims
            .Where(claim => claim.RoleId == RoleId && claim.ClaimType == LembosClaims.Permission)
            .Select(claim => claim.ClaimValue!)
            .OrderBy(value => value)
            .ToArrayAsync();
    }

    // Why: the grant that went missing. Two re-scopes read the role together; the second's grant lost the save on
    // the role's stamp, its result was never checked, and the sync was told the role grants what it asked for.
    [TestMethod]
    public async Task ARescopeThatLosesTheRace_GrantsWhatIsStillMissing_Once()
    {
        // Given
        await using (var context = NewContext())
        {
            context.Roles.Add(Role());
            await context.SaveChangesAsync();
        }

        await using var services = Services(async rival =>
        {
            rival.RoleClaims.Add(Grants(PermissionNames.DeliveryReleasesRead));
            (await rival.Roles.SingleAsync()).ConcurrencyStamp = Guid.NewGuid().ToString();
        });

        // When
        var result = await SyncAsync(services, PermissionNames.DeliveryReleasesRead, PermissionNames.AutomationWorkflowsRead);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);
        Assert.AreSequenceEqual(
            [PermissionNames.AutomationWorkflowsRead, PermissionNames.DeliveryReleasesRead], await PermissionsAsync());
    }

    // Why: a role the Orchestrator has just created reaches Identity from every sync that names it. Two inserting it
    // at once collide on its id, which Identity throws rather than reports — the sync failed for a role that exists.
    [TestMethod]
    public async Task TwoSyncsCreatingOneRole_LeaveOneRole_WithWhatWasAsked()
    {
        // Given
        await using var services = Services(rival =>
        {
            rival.Roles.Add(Role());
            return Task.CompletedTask;
        });

        // When
        var result = await SyncAsync(services, PermissionNames.DeliveryReleasesRead);

        // Then
        Assert.IsInstanceOfType<NoContent>(result);

        await using var verify = NewContext();
        Assert.AreEqual(1, await verify.Roles.CountAsync());
        Assert.AreSequenceEqual([PermissionNames.DeliveryReleasesRead], await PermissionsAsync());
    }

    /// <summary>Lets <paramref name="rival"/> run once, the first time this context is about to save the role.</summary>
    private sealed class RacedOnce(Func<Task> rival) : SaveChangesInterceptor
    {
        private bool _raced;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var savingTheRole = eventData.Context!.ChangeTracker
                .Entries<IdentityRole<Guid>>()
                .Any(entry => entry.State is EntityState.Added or EntityState.Modified);

            if (!_raced && savingTheRole)
            {
                _raced = true;
                await rival();
            }

            return result;
        }
    }
}
