using System.Text.Json;
using Lembos.Core.Execution;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// A directory member's first sign-in making their account, and what that account owes, as one commit (ADR010).
/// </summary>
/// <remarks>
/// Against a relational store, as the activation's tests are, because the claim is about a transaction: the trigger
/// must land with the link that completes the account, and never for an account rolled back.
/// </remarks>
[TestClass]
public class DirectoryArrivalTests
{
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

    private async Task<ApplicationUser?> ArriveAsync(string externalId, string email)
    {
        await using var scope = _services.CreateAsyncScope();
        var (account, _) = await DirectoryAccounts.CreateAsync(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            new UserLoginInfo("GitHub", externalId, "GitHub"),
            email,
            "Ada Lovelace",
            NullLogger.Instance,
            scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            owed: created => DirectoryArrival.Trigger(created));

        return account;
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);

    // Why: an account the Orchestrator never hears of signs in to a platform with no record of them, and nothing later
    // would tell it — so the account, its link and the trigger are one commit.
    [TestMethod]
    public async Task AnArrival_MakesADirectoryAccount_AndOwesTheOrchestratorItsRecord()
    {
        // When
        var account = await ArriveAsync("583231", "ada@example.test");

        // Then
        await using var verify = NewContext();
        var stored = await verify.Users.SingleAsync();
        Assert.AreEqual(account!.Id, stored.Id);
        Assert.AreEqual("GitHub", stored.DirectoryProvider, "the guards on unlinking and passwords key on this");
        Assert.AreEqual("583231", (await verify.UserLogins.SingleAsync()).ProviderKey);

        var trigger = await verify.WorkflowTriggers.SingleAsync();
        Assert.AreEqual(PlatformWorkflows.DirectoryArrival, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.DirectorySyncQueue, trigger.TaskQueue);
        Assert.AreEqual(
            new DirectoryArrivalRequest(stored.Id, "Ada Lovelace", "ada@example.test"),
            JsonSerializer.Deserialize<DirectoryArrivalRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: a link that fails rolls the account back, and a trigger left behind would register somebody in the
    // Orchestrator whose account does not exist.
    [TestMethod]
    public async Task AnArrivalWhoseLinkFails_LeavesNoAccountAndNothingOwed()
    {
        // Given — the login already belongs to somebody else
        await ArriveAsync("583231", "ada@example.test");

        // When
        var second = await ArriveAsync("583231", "grace@example.test");

        // Then
        Assert.IsNull(second);
        await using var verify = NewContext();
        Assert.AreEqual(1, await verify.Users.CountAsync());
        Assert.AreEqual(1, await verify.WorkflowTriggers.CountAsync());
    }
}
