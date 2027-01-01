using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Infrastructure.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Lembos.Orchestrator.Infrastructure.Security;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Seeding;

/// <summary>
/// What a new installation's built-in machines can reach, and that an operator's narrowing survives a restart.
/// </summary>
[TestClass]
public class OrchestratorDbContextSeedTests
{
    public TestContext TestContext { get; set; } = null!;

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Initialize() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: a machine is never a group member, and a fresh installation grants none a subtree, so without this
    // the Execution Agent reached nothing — every connection check and every run was refused on ownership,
    // on any installation that had not seeded the sample organisation.
    [TestMethod]
    public async Task SeedAsync_FreshInstallation_BuiltInMachinesReachAsDeclared()
    {
        // When
        await SeedAsync();

        // Then
        await using var context = _database.NewContext();

        foreach (var declared in BuiltInServiceAccounts.All)
        {
            var account = await ServiceAccountAsync(context, declared.Id);

            Assert.AreEqual(declared.ReachesWholeOrganization, account.ReachesWholeOrganization, declared.Name);

            // A revocable grant, not the bypass: HasUnboundedReach is the platform principal's alone.
            Assert.IsFalse(account.HasUnboundedReach, declared.Name);
        }

        Assert.IsTrue((await ServiceAccountAsync(context, BuiltInServiceAccounts.ExecutionAgent.Id)).ReachesWholeOrganization);
    }

    // Why: the default is applied when the account is created and never again. Reconciling it on every start,
    // as the accounts' roles are, would silently widen an agent an operator had narrowed to one tribe.
    [TestMethod]
    public async Task SeedAsync_OperatorNarrowedTheAgent_StaysNarrowedOnTheNextStart()
    {
        // Given
        await SeedAsync();

        await using (var context = _database.NewContext())
        {
            var agent = await ServiceAccountAsync(context, BuiltInServiceAccounts.ExecutionAgent.Id, tracked: true);
            agent.RevokeOrganizationReach(PlatformPrincipal.Id);
            await context.SaveChangesAsync(TestContext.CancellationToken);
        }

        // When
        await SeedAsync();

        // Then
        await using var reread = _database.NewContext();
        Assert.IsFalse((await ServiceAccountAsync(reread, BuiltInServiceAccounts.ExecutionAgent.Id)).ReachesWholeOrganization);
    }

    // Why: the platform's own account cannot be edited, so an installation made before it had a description would show an
    // empty one for good.
    [TestMethod]
    public async Task SeedAsync_PlatformAccountWithoutADescription_GetsItOnTheNextStart()
    {
        // Given
        await SeedAsync();

        await using (var context = _database.NewContext())
        {
            var platform = await ServiceAccountAsync(context, PlatformPrincipal.Id, tracked: true);
            platform.UpdateMetadata(null, PlatformPrincipal.Id);
            await context.SaveChangesAsync(TestContext.CancellationToken);
        }

        // When
        await SeedAsync();

        // Then
        await using var reread = _database.NewContext();
        Assert.AreEqual(
            PlatformPrincipal.Description, (await ServiceAccountAsync(reread, PlatformPrincipal.Id)).Description);
    }

    private async Task SeedAsync()
    {
        await using var context = _database.NewContext();

        var seed = new OrchestratorDbContextSeed(
            new PlatformSeedConfig(null),
            new CredentialsConfig(),
            new SampleDataSeeder(
                new SampleDataConfig { Enabled = false },
                new StubCredentialProtector(),
                NullLogger<SampleDataSeeder>.Instance),
            NullLogger<OrchestratorDbContextSeed>.Instance);

        // A fresh installation has no documentation, so its index reads nothing from the store.
        using var folder = new TranscriptFolder();
        var services = new ServiceCollection()
            .AddSingleton<IDocumentationIndex>(new DocumentationIndex(
                context,
                new DocumentationStore(new FileTranscriptObjects(folder.Root), folder.Protector),
                DocumentationSearchLanguage.Default,
                NullLogger<DocumentationIndex>.Instance))
            .BuildServiceProvider();

        await seed.SeedAsync(context, services, TestContext.CancellationToken);
    }

    private Task<ServiceAccount> ServiceAccountAsync(
        OrchestratorDbContext context, Guid id, bool tracked = false)
    {
        var accounts = context.Principals.OfType<ServiceAccount>();
        return (tracked ? accounts : accounts.AsNoTracking())
            .SingleAsync(account => account.Id == id, TestContext.CancellationToken);
    }
}
