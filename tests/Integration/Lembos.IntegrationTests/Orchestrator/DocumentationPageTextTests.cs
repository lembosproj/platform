using System.Text.Json;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>That one page of an entity's documentation is answered as Markdown on Postgres (ADR021).</summary>
[TestClass]
public class DocumentationPageTextTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: the handler tests run on SQLite, and a filter Npgsql cannot translate fails only when it runs.
    [TestMethod]
    public async Task APageThatIsNotThere_IsNull_AndNotAnError()
    {
        await using var context = NewContext();
        var subjectId = await context.Documentation.AsNoTracking()
            .Select(documentation => documentation.Subject.Id).FirstAsync(TestContext.CancellationToken);
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);

        var response = await PlatformCalls.GraphQlAsync(
            token,
            """query Page($id: UUID!) { documentationPageText(subjectId: $id, path: "no-such-page.md") { markdown commit } }""",
            new { id = subjectId }, TestContext.CancellationToken);

        Assert.IsEmpty(PlatformCalls.ErrorCodesOf(response), response.ToString());
        Assert.AreEqual(
            JsonValueKind.Null, response.GetProperty("data").GetProperty("documentationPageText").ValueKind);
    }

    // Why: no test here reads a repository over the network, so the read is recorded in a transaction that is never
    // committed. It changes nothing for the other tests.
    [TestMethod]
    public async Task APageThatWasRead_IsItsMarkdown_WithItsEntityAndCommit()
    {
        await using var context = NewContext();
        await using var transaction = await context.Database.BeginTransactionAsync(TestContext.CancellationToken);

        // An entity has one documentation, and every sample component has one.
        var component = await context.Components.AsNoTracking().FirstAsync(TestContext.CancellationToken);
        await context.Documentation.Where(existing => existing.Subject.Id == component.Id)
            .ExecuteDeleteAsync(TestContext.CancellationToken);
        var source = new DocumentationSource("https://example.com/shop/checkout.git", "main", "docs");
        var documentation = Documentation.Of(
            EntityRef.To(CatalogEntityTypes.Component, component.Id), GlobalAdminUser.Id);
        documentation.SetSource(source, GlobalAdminUser.Id);
        var readId = documentation.StartRead(DateTimeOffset.UtcNow)!.Value;
        documentation.CompleteRead(
            readId, source, "abc", [new DocumentationFile(0, "README.md", "Checkout", 11)], DocumentationLimits.Default,
            DateTimeOffset.UtcNow, GlobalAdminUser.Id);
        context.Documentation.Add(documentation);
        await context.SaveChangesAsync(TestContext.CancellationToken);

        var reader = new DocumentationPageReader(context, new OnePage());
        var page = await reader.ReadAsync(component.Id, [CatalogEntityTypes.Component], null, TestContext.CancellationToken);

        Assert.IsNotNull(page);
        Assert.AreEqual("# Checkout\n", page.Markdown);
        Assert.AreEqual(component.Name.ToString(), page.SubjectName);
        Assert.AreEqual("abc", page.Commit);
        Assert.IsNull(
            await reader.ReadAsync(component.Id, [CatalogEntityTypes.Api], null, TestContext.CancellationToken),
            "A reader who may not read the entity was given its documentation.");
    }

    private sealed class OnePage : IDocumentationStore
    {
        public Task WriteAsync(Guid documentationId, Guid readId, int index, byte[] content, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<byte[]?> ReadAsync(Guid documentationId, Guid readId, int index, CancellationToken ct = default) =>
            Task.FromResult<byte[]?>("# Checkout\n"u8.ToArray());

        public Task RemoveAllButAsync(Guid documentationId, IReadOnlyCollection<Guid> keep, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private static OrchestratorDbContext NewContext() =>
        new(new DbContextOptionsBuilder<OrchestratorDbContext>().UseNpgsql(LembosApp.OrchestratorConnectionString).Options);
}
