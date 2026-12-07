using System.Diagnostics;
using Lembos.ServiceDefaults.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>What the migration service's spans contain: the migration, and apart from it the seed.</summary>
[TestClass]
public class MigrationTracingTests
{
    public TestContext TestContext { get; set; } = null!;

    private sealed class SeededContext(DbContextOptions<SeededContext> options) : DbContext(options);

    // Why: everything the seed writes carries the trace it is written under, the workflows it owes among them, and each
    // workflow passes that trace on to the work it causes. Seeded under the migration's span, a sample's first builds
    // and every sync after them read as one trace of thousands of spans, with a migration at its root.
    [TestMethod]
    public async Task TheSeedRunsUnderASpanOfItsOwn_NotUnderTheMigrations()
    {
        // Given
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var provider = new ServiceCollection()
            .AddLogging()
            .AddDbContext<SeededContext>(options => options.UseSqlite(connection))
            .BuildServiceProvider();

        var ended = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Lembos.Migrations",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => ended.Add(activity.OperationName)
        };
        ActivitySource.AddActivityListener(listener);

        (string? Name, string? Parent, List<string> EndedBefore)? seeded = null;
        var service = new MigrationHostedService<SeededContext>(provider, (_, _, _) =>
        {
            seeded = (Activity.Current?.OperationName, Activity.Current?.Parent?.OperationName, [.. ended]);
            return Task.CompletedTask;
        });

        // When
        await service.StartingAsync(TestContext.CancellationToken);

        // Then
        Assert.IsNotNull(seeded);
        Assert.AreEqual("seed SeededContext", seeded.Value.Name);
        Assert.IsNull(seeded.Value.Parent, "The seed's span has a parent: it still runs under the migration's.");
        Assert.AreSequenceEqual(["migrate SeededContext"], seeded.Value.EndedBefore);
    }
}
