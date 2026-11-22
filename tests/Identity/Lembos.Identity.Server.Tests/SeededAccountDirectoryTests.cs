using Lembos.Core.Authorization;
using Lembos.Identity.Server.Endpoints;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>That a directory sync never reaches the accounts both services seed.</summary>
[TestClass]
public sealed class SeededAccountDirectoryTests
{
    private const string Provider = "Entra";

    private SqliteConnection _connection = null!;
    private ServiceProvider _services = null!;

    [TestInitialize]
    public void Setup()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(_connection));
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<ApplicationDbContext>();

        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreated();
    }

    [TestCleanup]
    public void Teardown()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    // Why: the bootstrap administrator, with a directory login linked, was listed among the directory's accounts. Not
    // on the roster, it was counted as a leaver and archived, and nothing could restore it: the one account meant to
    // work when the directory does not (found in the AKS install test of 1.0.0-rc.1).
    [TestMethod]
    public async Task TheDirectorysAccounts_LeaveOutTheBootstrapAdministrator()
    {
        // Given
        using var scope = _services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var person = await LinkedAsync(users, Guid.CreateVersion7(), "person@example.test", "person-external-id");
        await LinkedAsync(users, GlobalAdminUser.Id, "admin@lembos.local", "admin-external-id");

        // When
        var listed = await AdminEndpoints.ListAsync(Provider, context);

        // Then
        var accounts = ((Ok<List<AdminEndpoints.ProvisionedAccountResponse>>)listed).Value!;
        Assert.AreEqual(person.Id, accounts.Single().Id);
    }

    // Why: the second guard. A sync that lists the administrator by any other path must still not archive it.
    [TestMethod]
    public async Task ArchivingTheBootstrapAdministrator_IsRefused_AndLeavesItActive()
    {
        // Given
        using var scope = _services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await LinkedAsync(users, GlobalAdminUser.Id, "admin@lembos.local", "admin-external-id");

        // When
        var archived = await AdminEndpoints.ArchiveAsync(
            GlobalAdminUser.Id, concurrencyToken: null, users, context, tokens: null!, authorizations: null!,
            NullLogger<ApplicationUser>.Instance, CancellationToken.None);

        // Then
        Assert.AreEqual(StatusCodes.Status409Conflict, ((ProblemHttpResult)archived).StatusCode);
        Assert.AreEqual(UserStatus.Active, (await users.FindByIdAsync(GlobalAdminUser.Id.ToString()))!.Status);
    }

    // Why: adopted by the directory, the administrator would take a member's name, address and owner, and from then
    // on be the directory's to archive.
    [TestMethod]
    public async Task AMemberLinkedToTheBootstrapAdministrator_IsNotAdopted()
    {
        // Given
        using var scope = _services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await LinkedAsync(users, GlobalAdminUser.Id, "admin@lembos.local", "admin-external-id");

        // When
        var provisioned = await AdminEndpoints.ProvisionAsync(
            new AdminEndpoints.ProvisionAccountRequest(Provider, "admin-external-id", "member@example.test", "A Member"),
            users, context, NullLogger<ApplicationUser>.Instance);

        // Then
        Assert.AreEqual(StatusCodes.Status409Conflict, ((ProblemHttpResult)provisioned).StatusCode);
        var administrator = (await users.FindByIdAsync(GlobalAdminUser.Id.ToString()))!;
        Assert.AreEqual("admin@lembos.local", administrator.Email);
        Assert.IsNull(administrator.DirectoryProvider);
    }

    private static async Task<ApplicationUser> LinkedAsync(
        UserManager<ApplicationUser> users, Guid id, string email, string externalId)
    {
        var user = new ApplicationUser
        {
            Id = id,
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = email,
            Status = UserStatus.Active
        };

        Assert.IsTrue((await users.CreateAsync(user)).Succeeded);
        Assert.IsTrue((await users.AddLoginAsync(user, new UserLoginInfo(Provider, externalId, Provider))).Succeeded);
        return user;
    }
}
