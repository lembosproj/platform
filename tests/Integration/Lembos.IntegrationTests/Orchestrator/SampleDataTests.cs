using Lembos.Core.Authorization;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Npgsql;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// That a started Orchestrator actually populates itself with the sample organization.
/// </summary>
/// <remarks>
/// A different question from the one the seeder's own tests ask. Those construct the seeder directly and
/// prove the sample is data the domain accepts; this proves the running service reaches it — that the
/// setting is bound under the name the host distributes, that the sample seeder is chained from the
/// essential one, and that it runs before the service reports healthy.
/// <para>
/// Every one of those is a wiring fact, invisible to a unit test and silent when broken: the Portal would
/// simply be empty, which looks like a Portal bug rather than a seeding one.
/// </para>
/// </remarks>
[TestClass]
public class SampleDataTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: the counts come from the same declaration the Orchestrator seeds from, so this fails if the
    // seeder stopped running, stopped finishing, or silently skipped a section — and keeps passing when
    // somebody adds a component, which is the point of not restating the numbers here.
    //
    // Counted over the sample's own rows rather than the whole table. The database is shared by the assembly
    // and tests are told to create what they need, so a table-wide count made every one of them a way to
    // break this: the first test to write a group failed this assertion with "holds 17 rows; the sample
    // declares 15", which says nothing about seeding. Equality is kept rather than relaxed to "at least",
    // because a seeder that ran twice is a real failure and only an exact count sees it.
    [TestMethod]
    public async Task TheSampleOrganizationIsSeeded()
    {
        await AssertCountAsync("Groups", Northwind.Groups.Length);
        await AssertCountAsync("BusinessDomains", Northwind.BusinessDomains.Length);
        await AssertCountAsync("SoftwareSystems", Northwind.SoftwareSystems.Length);
        await AssertCountAsync("Components", Northwind.Components.Length);
        await AssertCountAsync("Apis", Northwind.Apis.Length);
        await AssertCountAsync("Resources", Northwind.ResourcesOn(SampleDataConfig.Aws).Length);
        await AssertCountAsync("Environments", Northwind.EnvironmentsOn(SampleDataConfig.Aws).Length);
    }

    // Why: the hierarchy is what the sample exists to show, and it is the part a raw insert would get wrong.
    // Asserting the join here rather than the row count proves the parent column actually points somewhere.
    [TestMethod]
    public async Task EveryCapabilityHangsOffABusinessArea()
    {
        await using var connection = await OpenAsync();

        // The type is stored by name, not by its numeric value — deliberately, so a reordering of the enum
        // cannot silently reinterpret every stored row.
        await using var command = new NpgsqlCommand(
            """
            SELECT COUNT(*)
            FROM "BusinessDomains" child
            LEFT JOIN "BusinessDomains" parent ON parent."Id" = child."ParentBusinessDomainId"
            WHERE child."Type" = @capability
              AND (parent."Id" IS NULL OR parent."Type" <> @businessArea)
            """, connection);

        command.Parameters.AddWithValue("capability", nameof(BusinessDomainType.Capability));
        command.Parameters.AddWithValue("businessArea", nameof(BusinessDomainType.BusinessArea));

        var orphaned = (long)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!;

        Assert.AreEqual(0L, orphaned,
            "A seeded capability is not nested under a business area, so the catalog tree is flat where it "
            + "should be two levels deep.");
    }

    // Why: the sample is written through the aggregates, not inserted as rows, and the audit trail is the
    // observable difference. If somebody ever "optimises" the seeder into bulk inserts, every audit view is
    // empty on a fresh installation and nothing else would say so.
    [TestMethod]
    public async Task SeedingLeftAnAuditTrail()
    {
        await using var connection = await OpenAsync();

        await using var command = new NpgsqlCommand(
            """SELECT COUNT(*) FROM "AuditLog" WHERE "EntityType" = 'component'""", connection);

        var entries = (long)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!;

        Assert.IsGreaterThanOrEqualTo(Northwind.Components.Length, entries,
            $"Only {entries} component audit entries exist for {Northwind.Components.Length} seeded "
            + "components. The sample was written around the domain rather than through it.");
    }

    /// <summary>
    /// How many rows of <paramref name="table"/> the sample seeder wrote.
    /// </summary>
    /// <remarks>
    /// Attributed by author. Everything the sample writes is created by the platform's own principal, and
    /// nothing else in this assembly can be — a test acts as a person or as a named service account — so this
    /// separates seeded rows from test rows without either side knowing about the other.
    /// <para>
    /// The platform's own built-ins share that author, so they are excluded by id. They are not sample data:
    /// they exist on every installation whether or not the sample is enabled.
    /// </para>
    /// </remarks>
    private async Task AssertCountAsync(string table, int expected)
    {
        await using var connection = await OpenAsync();

        // The table name is a constant from this file, never input — parameters cannot name a relation.
        await using var command = new NpgsqlCommand(
            $"""
             SELECT COUNT(*) FROM "{table}"
             WHERE "CreatedById" = @author AND NOT ("Id" = ANY(@builtIn))
             """, connection);

        command.Parameters.AddWithValue("author", PlatformPrincipal.Id);
        command.Parameters.AddWithValue("builtIn", BuiltInIds);

        var actual = (long)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!;

        Assert.AreEqual((long)expected, actual,
            $"\"{table}\" holds {actual} rows seeded by the platform principal; the sample declares {expected}.");
    }

    /// <summary>
    /// Ids the platform seeds for itself, across every table this class counts. Listed together rather than
    /// per table because a built-in added to one module should not quietly change another module's count.
    /// </summary>
    private static readonly Guid[] BuiltInIds =
    [
        BuiltInGroups.PlatformGroupId
    ];

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);
        return connection;
    }
}
