using Lembos.Core.Execution;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// That activating an account and recording what the Orchestrator is owed are one commit.
/// </summary>
/// <remarks>
/// The half of the durable-trigger design that lives on this side, and the reason Identity holds a trigger
/// table for a single case. A person who is Active here and still Invited in the Orchestrator is a person
/// nothing will ever reconcile — no further event is coming, and the activation that would have announced
/// them has already happened.
/// <para>
/// Against a real relational store rather than the fake used elsewhere in this project, because the claim
/// under test is about a transaction: <c>UserManager.UpdateAsync</c> is what calls <c>SaveChanges</c>, and
/// the guarantee is that the trigger staged beforehand rides along with it.
/// </para>
/// </remarks>
[TestClass]
public class AccountActivationTests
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

    // Why: the guarantee itself. If the trigger were written by anything downstream of the update, a crash
    // in between would leave somebody able to sign in here and invited forever there.
    [TestMethod]
    public async Task Activate_WritesTheStatusAndTheTriggerInOneCommit()
    {
        // Given
        var account = await SeedAsync(UserStatus.Invited);

        // When
        await using (var scope = Scope(out var manager, out var triggers, out _))
        {
            var reloaded = await manager.FindByIdAsync(account.Id.ToString());
            var result = await AccountActivation.ActivateAsync(manager, triggers, reloaded!);

            Assert.IsTrue(result.Succeeded);
        }

        // Then — read back on a fresh context
        await using var verify = NewContext();

        Assert.AreEqual(UserStatus.Active, (await verify.Users.SingleAsync()).Status);

        var trigger = await verify.WorkflowTriggers.SingleAsync();
        Assert.AreEqual(PlatformWorkflows.UserActivation, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.IdentitySyncQueue, trigger.TaskQueue);
        Assert.AreEqual($"account-{account.Id}", trigger.PartitionKey);
        Assert.AreEqual(typeof(UserActivationRequest).AssemblyQualifiedName, trigger.PayloadType);
    }

    // Why: the other half. A failed update must take the trigger down with it, or a workflow would go and
    // activate somebody in the Orchestrator whose activation never saved here.
    [TestMethod]
    public async Task Activate_WhenTheUpdateFails_LeavesNoTrigger()
    {
        // Given
        var account = await SeedAsync(UserStatus.Invited);

        // When — a stale concurrency stamp, which is how Identity detects a lost update
        await using (var scope = Scope(out var manager, out var triggers, out var context))
        {
            var reloaded = await context.Users.SingleAsync();
            reloaded.ConcurrencyStamp = Guid.NewGuid().ToString();

            await using (var interloper = NewContext())
            {
                var theirs = await interloper.Users.SingleAsync();
                theirs.ConcurrencyStamp = Guid.NewGuid().ToString();
                await interloper.SaveChangesAsync();
            }

            var result = await AccountActivation.ActivateAsync(manager, triggers, reloaded);

            Assert.IsFalse(result.Succeeded, "a concurrency clash must be reported, not swallowed");
        }

        // Then
        await using var verify = NewContext();
        Assert.IsEmpty(await verify.WorkflowTriggers.ToListAsync());
        Assert.AreEqual(UserStatus.Invited, (await verify.Users.SingleAsync()).Status);
    }

    // Why: an account already active has nothing owed. Without the guard, every subsequent sign-in would put
    // another trigger on the table for work that was done the first time.
    [TestMethod]
    public async Task Activate_ForAnAccountAlreadyActive_WritesNothing()
    {
        // Given
        await SeedAsync(UserStatus.Active);

        // When
        await using (var scope = Scope(out var manager, out var triggers, out _))
        {
            var reloaded = await manager.FindByIdAsync((await NewContext().Users.SingleAsync()).Id.ToString());
            var result = await AccountActivation.ActivateAsync(manager, triggers, reloaded!);

            Assert.IsTrue(result.Succeeded);
        }

        // Then
        await using var verify = NewContext();
        Assert.IsEmpty(await verify.WorkflowTriggers.ToListAsync());
    }

    private async Task<ApplicationUser> SeedAsync(UserStatus status)
    {
        var account = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "ada@lembos.test",
            Email = "ada@lembos.test",
            DisplayName = "Ada",
            Status = status,
            Type = AccountType.Human,
            // Seeded directly rather than through UserManager, which would normally stamp these. Identity
            // refuses to update an account without a security stamp, so a row inserted around it has to
            // carry one.
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
            NormalizedUserName = "ADA@LEMBOS.TEST",
            NormalizedEmail = "ADA@LEMBOS.TEST"
        };

        await using var context = NewContext();
        context.Users.Add(account);
        await context.SaveChangesAsync();

        return account;
    }

    private ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);

    /// <summary>A scope holding one context, and the manager and writer that share it.</summary>
    private AsyncServiceScope Scope(
        out UserManager<ApplicationUser> manager,
        out IWorkflowTriggerWriter triggers,
        out ApplicationDbContext context)
    {
        var scope = _services.CreateAsyncScope();

        manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // The real writer over that same context — the sharing is the thing under test, so substituting it
        // would test nothing.
        triggers = new WorkflowTriggerWriterFor(context);

        return scope;
    }

    /// <summary>
    /// The package's writer is internal to it, so this restates the one line it does: stage the row on the
    /// caller's context and let the caller's commit persist it.
    /// </summary>
    private sealed class WorkflowTriggerWriterFor(ApplicationDbContext context) : IWorkflowTriggerWriter
    {
        public void Enqueue(WorkflowTrigger trigger) => context.WorkflowTriggers.Add(trigger);
    }
}
