using System.Text.Json;
using GreenDonut.Data;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Infrastructure.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// That documentation search reaches Postgres's full-text search: the column, trigger and index the migration adds,
/// and the SQL search sends through Npgsql, narrowed to what the reader may read and paged after it (ADR021).
/// </summary>
/// <remarks>
/// The handler tests run on SQLite, which has none of it and matches words as text, so only a started platform proves
/// the Postgres half. Sections are written into the index directly, beside the sample's own documentation, so no test
/// reads a repository over the network. Each uses a word of its own, so the sample's pages never match. Their pages are
/// in no store, so a match carries no line: the handler tests cover the line.
/// </remarks>
[TestClass]
public class DocumentationSearchTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Search = """
        query Search($text: String!) {
          searchDocumentation(text: $text, first: 10) {
            totalCount
            nodes { path heading anchor excerpt marks { start length } subjects { type name path } }
          }
        }
        """;

    // Why: a migration whose column, trigger or index failed, or SQL Npgsql could not bind, leaves search refusing
    // every query on a real installation while every test on SQLite passes. A page the store does not have must cost
    // a match its line, not fail the search.
    [TestMethod]
    public async Task AWord_IsFoundByItsOtherForm_UnderItsHeading()
    {
        var word = NewWord();
        var sections = await AddSectionsAsync(("component", 1, $"Rotate the {word}s before every release."));

        try
        {
            var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);
            var response = await PlatformCalls.GraphQlAsync(
                token, Search, new { text = $"{word} -draft" }, TestContext.CancellationToken);

            Assert.IsEmpty(PlatformCalls.ErrorCodesOf(response), response.ToString());
            var found = response.GetProperty("data").GetProperty("searchDocumentation");
            Assert.AreEqual(1, found.GetProperty("totalCount").GetInt32(), response.ToString());

            var match = found.GetProperty("nodes")[0];
            Assert.AreEqual("runbook.md", match.GetProperty("path").GetString());
            Assert.AreEqual("Rotating it", match.GetProperty("heading").GetString());
            Assert.AreEqual("doc-rotating-it", match.GetProperty("anchor").GetString());
            Assert.AreEqual(JsonValueKind.Null, match.GetProperty("excerpt").ValueKind, response.ToString());
            Assert.AreEqual(0, match.GetProperty("marks").GetArrayLength(), response.ToString());
        }
        finally
        {
            await RemoveAsync(sections);
        }
    }

    // Why: the pages' text stays in the encrypted store (ADR021). A trigger or check lost from the migration would keep
    // every section's text in the database in plain view, and search would still work.
    [TestMethod]
    public async Task ASection_IsKeptAsItsWordsStems_WithoutItsText()
    {
        var word = NewWord();
        var sections = await AddSectionsAsync(("component", 1, $"Rotate the {word}s before every release."));

        try
        {
            await using var connection = await OpenAsync();
            await using var read = new NpgsqlCommand(
                """SELECT "IndexedText", "Search"::text FROM "DocumentationSections" WHERE "Id" = @id""", connection);
            read.Parameters.AddWithValue("id", sections[0]);

            await using (var row = await read.ExecuteReaderAsync(TestContext.CancellationToken))
            {
                Assert.IsTrue(await row.ReadAsync(TestContext.CancellationToken));
                Assert.IsTrue(row.IsDBNull(0), "The section's text was kept.");
                StringAssert.Contains(row.GetString(1), "'releas'");
            }

            await using var keep = new NpgsqlCommand(
                """UPDATE "DocumentationSections" SET "IndexedText" = 'kept' WHERE "Id" = @id""", connection);
            keep.Parameters.AddWithValue("id", sections[0]);

            await Assert.ThrowsAsync<PostgresException>(() => keep.ExecuteNonQueryAsync(TestContext.CancellationToken));
        }
        finally
        {
            await RemoveAsync(sections);
        }
    }

    // Why: documentation is read under its entity's read permission. A search that matched in SQL and was filtered
    // afterwards would count, and page by, what the reader may not see.
    [TestMethod]
    public async Task WhatTheReaderMayNotRead_IsLeftOut_AndThePagesCountOnlyTheRest()
    {
        var word = NewWord();
        var sections = await AddSectionsAsync(
            ("component", 3, $"The {word} is rotated nightly."),
            ("blueprint", 2, $"The {word} module rotates it."));

        try
        {
            await using var context = NewContext();
            var search = new DocumentationSearch(
                context, DocumentationSearchLanguage.Default, new NoPages(), NullLogger<DocumentationSearch>.Instance);

            var first = await search.SearchAsync(word, ["component"], null, new PagingArguments(2), TestContext.CancellationToken);

            Assert.AreEqual(3, first.TotalCount);
            Assert.HasCount(2, first.Items);
            Assert.IsTrue(first.HasNextPage);
            Assert.IsTrue(first.Items.All(match => match.Subjects.All(subject => subject.Type == "component")));

            var second = await search.SearchAsync(
                word, ["component"], null, new PagingArguments(2, after: first.CreateCursor(first.Entries[^1])),
                TestContext.CancellationToken);

            Assert.HasCount(1, second.Items);
            Assert.IsFalse(second.HasNextPage);
            Assert.AreEqual("component", second.Items[0].Subjects[0].Type);
            Assert.IsFalse(first.Items.Concat(second.Items).Select(match => match.Id).GroupBy(id => id).Any(ids => ids.Count() > 1),
                "a match was listed on two pages");

            var everything = await search.SearchAsync(word, ["component", "blueprint"], null, new PagingArguments(10),
                TestContext.CancellationToken);

            Assert.AreEqual(5, everything.TotalCount);
        }
        finally
        {
            await RemoveAsync(sections);
        }
    }

    /// <summary>A word no page holds. Letters only: Postgres stems no word with a digit in it.</summary>
    private static string NewWord() =>
        "zebracorn" + string.Concat(Guid.NewGuid().ToString("N")[..10].Select(digit => (char)('a' + Convert.ToInt32(digit.ToString(), 16))));

    /// <summary>Writes sections beside a sample entity's documentation of each type, as the index would.</summary>
    private async Task<List<Guid>> AddSectionsAsync(params (string SubjectType, int Count, string Text)[] wanted)
    {
        List<Guid> added = [];
        await using var connection = await OpenAsync();

        foreach (var (subjectType, count, text) in wanted)
        {
            for (var each = 0; each < count; each++)
            {
                var id = Guid.CreateVersion7();

                await using var insert = new NpgsqlCommand(
                    """
                    INSERT INTO "DocumentationSections"
                        ("Id", "DocumentationId", "SubjectType", "SubjectId", "ReadId", "Path", "PageTitle", "Heading",
                         "Anchor", "PageIndex", "Order", "IndexedText", "Language")
                    SELECT @id, d."Id", d."SubjectType", d."SubjectId", @read, @path, 'Runbook', 'Rotating it',
                           'doc-rotating-it', 0, @order, @text, 'english'
                    FROM "Documentation" d
                    WHERE d."SubjectType" = @type
                    ORDER BY d."Id"
                    LIMIT 1
                    """, connection);
                insert.Parameters.AddWithValue("id", id);
                insert.Parameters.AddWithValue("read", Guid.CreateVersion7());
                insert.Parameters.AddWithValue("order", each);
                insert.Parameters.AddWithValue("text", text);
                insert.Parameters.AddWithValue("type", subjectType);
                // A page of its own each, so no two are one page shown by two entities, which a search lists once.
                insert.Parameters.AddWithValue("path", each == 0 && subjectType == "component" ? "runbook.md" : $"runbook-{subjectType}-{each}.md");

                Assert.AreEqual(1, await insert.ExecuteNonQueryAsync(TestContext.CancellationToken),
                    $"The sample seeds no {subjectType}'s documentation to put a section beside.");
                added.Add(id);
            }
        }

        return added;
    }

    private async Task RemoveAsync(List<Guid> sections)
    {
        await using var connection = await OpenAsync();
        await using var delete = new NpgsqlCommand("""DELETE FROM "DocumentationSections" WHERE "Id" = ANY(@ids)""", connection);
        delete.Parameters.AddWithValue("ids", sections.ToArray());
        await delete.ExecuteNonQueryAsync(TestContext.CancellationToken);
    }

    /// <summary>A store with no pages in it, as the sections written here have none.</summary>
    private sealed class NoPages : IDocumentationStore
    {
        public Task WriteAsync(Guid documentationId, Guid readId, int index, byte[] content, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<byte[]?> ReadAsync(Guid documentationId, Guid readId, int index, CancellationToken ct = default) =>
            Task.FromResult<byte[]?>(null);

        public Task RemoveAllButAsync(Guid documentationId, IReadOnlyCollection<Guid> keep, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private static OrchestratorDbContext NewContext() =>
        new(new DbContextOptionsBuilder<OrchestratorDbContext>().UseNpgsql(LembosApp.OrchestratorConnectionString).Options);

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);
        return connection;
    }
}
