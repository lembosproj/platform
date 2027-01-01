using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Catalog;

/// <summary>Which documentation a push reads again, through the handler and the database.</summary>
[TestClass]
public class DocumentationOnPushTests
{
    private const string Repository = "https://github.com/acme/payments";

    private OrchestratorDatabase _database = null!;
    private Guid _pipelineId;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _pipelineId = TestData.SeedPrincipals(_database.Context).Actor.Id;
        _database.Context.SaveChanges();
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>An entity's documentation that was read once, so nothing is asked for until a push asks.</summary>
    private async Task<Guid> ReadFromAsync(string repository, string reference, string folder)
    {
        var source = new DocumentationSource(repository, reference, folder);
        var documentation = Documentation.Of(EntityRef.To(CatalogEntityTypes.Component, Guid.NewGuid()), _pipelineId);
        documentation.SetSource(source, _pipelineId);
        End(documentation, documentation.StartRead(DateTimeOffset.UtcNow)!.Value);

        await using var writing = _database.NewContext();
        new DocumentationRepository(writing).Add(documentation);
        await writing.SaveChangesAsync();
        return documentation.Id;
    }

    private void End(Documentation documentation, Guid readId) => documentation.CompleteRead(
        readId, documentation.Source!, "abc", [new DocumentationFile(0, "README.md", "Payments", 10)],
        DocumentationLimits.Default, DateTimeOffset.UtcNow, _pipelineId);

    private async Task<int> PushAsync(string repository, string reference, params string[]? changedPaths)
    {
        await using var writing = _database.NewContext();
        var reads = await new RefreshDocumentationOnPushCommandHandler(
                new DocumentationRepository(writing), new TestPrincipal(_pipelineId))
            .Handle(new RefreshDocumentationOnPushCommand(repository, reference, changedPaths), CancellationToken.None);
        await writing.SaveChangesAsync();
        return reads;
    }

    private async Task<List<Guid>> AskedForAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.Documentation
            .Where(documentation => documentation.ReadRequestedAt != null)
            .Select(documentation => documentation.Id)
            .ToListAsync();
    }

    // Why: the pipeline knows its repository by one address, and a source may be cloned by another. Compared as
    // written, a push would read nothing and say that it succeeded.
    [TestMethod]
    [DataRow("https://github.com/acme/payments")]
    [DataRow("https://github.com/acme/payments.git")]
    [DataRow("git@github.com:acme/payments.git")]
    [DataRow("ssh://git@github.com/acme/payments.git")]
    [DataRow("https://github.com/Acme/Payments/")]
    public async Task OneRepository_IsMatchedHoweverItIsWritten(string written)
    {
        // Given
        await ReadFromAsync("https://github.com/acme/payments", "main", "docs");
        await ReadFromAsync("https://github.com/acme/payments.git", "main", "docs");
        await ReadFromAsync("git@github.com:acme/payments.git", "main", "docs");

        // When / Then
        Assert.AreEqual(3, await PushAsync(written, "main", "docs/run.md"));
    }

    [TestMethod]
    [DataRow("https://github.com/acme/payments-api")]
    [DataRow("https://github.com/other/payments")]
    [DataRow("https://gitlab.com/acme/payments")]
    public async Task AnotherRepository_IsNotRead(string pushed)
    {
        // Given
        await ReadFromAsync(Repository, "main", "docs");

        // When / Then
        Assert.AreEqual(0, await PushAsync(pushed, "main", "docs/run.md"));
        Assert.IsEmpty(await AskedForAsync());
    }

    [TestMethod]
    [DataRow("main", "refs/heads/main")]
    [DataRow("refs/heads/main", "main")]
    [DataRow("v1.2.0", "refs/tags/v1.2.0")]
    [DataRow("release/1.2", "refs/heads/release/1.2")]
    public async Task ARef_IsMatchedByItsName(string source, string pushed)
    {
        // Given
        await ReadFromAsync(Repository, source, "docs");

        // When / Then
        Assert.AreEqual(1, await PushAsync(Repository, pushed, "docs/run.md"));
    }

    [TestMethod]
    public async Task ASourceOnAnotherRef_IsNotRead()
    {
        // Given
        await ReadFromAsync(Repository, "release/main", "docs");

        // When / Then
        Assert.AreEqual(0, await PushAsync(Repository, "main", "docs/run.md"));
    }

    [TestMethod]
    [DataRow("docs/api", "docs/api/orders.md", 1)]
    [DataRow("docs/api", "docs/api/v1/orders.md", 1)]
    [DataRow("docs", "docs/api/orders.md", 1)]
    [DataRow("docs/api", "/docs/api/orders.md", 1)]
    [DataRow("docs/api", "./docs/api/orders.md", 1)]
    [DataRow("docs/api", "docs/apis/orders.md", 0)]
    [DataRow("docs/api", "docs/README.md", 0)]
    [DataRow("docs/api", "src/docs/api/orders.md", 0)]
    public async Task AFolder_HoldsWhatIsUnderIt(string folder, string changed, int reads)
    {
        // Given
        await ReadFromAsync(Repository, "main", folder);

        // When / Then
        Assert.AreEqual(reads, await PushAsync(Repository, "main", changed));
    }

    [TestMethod]
    public async Task ASourceAtTheRepositorysRoot_HoldsEveryFile()
    {
        // Given
        var root = await ReadFromAsync(Repository, "main", "");
        await ReadFromAsync(Repository, "main", "docs");

        // When
        var reads = await PushAsync(Repository, "main", "src/Program.cs");

        // Then
        Assert.AreEqual(1, reads);
        Assert.AreSequenceEqual([root], await AskedForAsync());
    }

    [TestMethod]
    public async Task SeveralFilesInOneFolder_ReadItOnce()
    {
        // Given
        var api = await ReadFromAsync(Repository, "main", "docs/api");
        var runbooks = await ReadFromAsync(Repository, "main", "docs/runbooks");
        await ReadFromAsync(Repository, "main", "docs/design");

        // When
        var reads = await PushAsync(Repository, "main", "docs/api/a.md", "docs/api/b.md", "docs/runbooks/c.md");

        // Then
        Assert.AreEqual(2, reads);
        Assert.AreSequenceEqual([api, runbooks], await AskedForAsync(), SequenceOrder.InAnyOrder);
    }

    // Why: a first push, a force push and a shallow checkout come with no files. Read as "nothing changed", they would
    // leave the documentation old with nobody told.
    [TestMethod]
    [DataRow(null)]
    [DataRow(new string[0])]
    [DataRow(new[] { " " })]
    public async Task WithNoChangedPaths_EverySourceOnTheRepositoryAndRef_IsRead(string[]? changedPaths)
    {
        // Given
        await ReadFromAsync(Repository, "main", "docs/api");
        await ReadFromAsync(Repository, "main", "");
        await ReadFromAsync(Repository, "next", "docs/api");
        await ReadFromAsync("https://github.com/acme/other", "main", "docs/api");

        // When / Then
        Assert.AreEqual(2, await PushAsync(Repository, "main", changedPaths));
    }

    [TestMethod]
    public async Task ARemovedSource_IsNotRead()
    {
        // Given
        var id = await ReadFromAsync(Repository, "main", "docs");

        await using (var writing = _database.NewContext())
        {
            (await new DocumentationRepository(writing).GetByIdAsync(id))!.SetSource(null, _pipelineId);
            await writing.SaveChangesAsync();
        }

        // When / Then
        Assert.AreEqual(0, await PushAsync(Repository, "main"));
    }

    // Why: a busy branch is pushed to faster than its documentation is read. A read per push would queue reads of
    // commits nobody will look at; no read after the running one would leave the last push unread.
    [TestMethod]
    public async Task ManyPushesWhileAReadRuns_AskForOneMore()
    {
        // Given
        var id = await ReadFromAsync(Repository, "main", "docs");
        await PushAsync(Repository, "main", "docs/a.md");
        var first = await StartAsync(id);

        // When
        await PushAsync(Repository, "main", "docs/b.md");
        await PushAsync(Repository, "main", "docs/c.md");
        await PushAsync(Repository, "main", "docs/d.md");

        // Then
        Assert.IsNotNull(first);
        Assert.IsNull(await StartAsync(id), "A read started while another ran.");
        await EndAsync(id, first.Value);

        var second = await StartAsync(id);
        Assert.IsNotNull(second);
        await EndAsync(id, second.Value);
        Assert.IsNull(await StartAsync(id), "The pushes asked for more than one further read.");
    }

    [TestMethod]
    public async Task AnAddressThatNamesNoRepository_IsRefused()
    {
        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => PushAsync("payments", "main"));

        // Then
        StringAssert.Contains(refused.Message, "'payments' is not a Git repository's address.");
    }

    private async Task<Guid?> StartAsync(Guid id)
    {
        await using var writing = _database.NewContext();
        var started = (await new DocumentationRepository(writing).GetByIdAsync(id))!.StartRead(DateTimeOffset.UtcNow);
        await writing.SaveChangesAsync();
        return started;
    }

    private async Task EndAsync(Guid id, Guid readId)
    {
        await using var writing = _database.NewContext();
        End((await new DocumentationRepository(writing).GetByIdAsync(id))!, readId);
        await writing.SaveChangesAsync();
    }
}
