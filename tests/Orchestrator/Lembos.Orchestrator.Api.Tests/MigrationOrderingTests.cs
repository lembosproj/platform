using Lembos.ServiceDefaults.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// When migrations run relative to the service accepting traffic.
/// </summary>
/// <remarks>
/// This is the cheap half of a guarantee whose expensive half needs a cold database: the schema has to exist
/// before the first request can reach it. The failure it prevents is not hypothetical — the Identity Server
/// reads its Data Protection key ring from a table these migrations create, and a request arriving before
/// they finished failed on the missing table with an error about cryptography rather than about schema.
/// </remarks>
[TestClass]
public class MigrationOrderingTests
{
    // Why: the ordering rests entirely on which interface the service implements, and that is invisible at
    // the call site — AddMigration reads the same either way, and a downgrade to plain IHostedService would
    // compile, start, and pass every other test. It would simply move migrations back to somewhere after
    // Kestrel binds, where they were, and the symptom would be an intermittent failure on cold start only.
    [TestMethod]
    public void MigrationsRunInTheStartingPhaseRatherThanAlongsideKestrel()
    {
        var service = typeof(MigrationExtensions).Assembly
            .GetType("Lembos.ServiceDefaults.Data.MigrationHostedService`1");

        Assert.IsNotNull(service, "MigrationHostedService was renamed; this test no longer checks anything.");

        Assert.IsTrue(
            typeof(IHostedLifecycleService).IsAssignableFrom(service),
            "The migration service is a plain IHostedService again. Hosted services start in registration "
            + "order and Kestrel's is registered by WebApplicationBuilder before any application code runs, "
            + "so this puts the schema back behind the open port.");
    }

    // Why: implementing the interface is not enough — the work has to be in StartingAsync specifically. A
    // service that implements IHostedLifecycleService but still migrates from StartAsync would satisfy the
    // check above and change nothing at all.
    [TestMethod]
    public void TheWorkIsDoneBeforeAnythingElseStarts()
    {
        var service = typeof(MigrationExtensions).Assembly
            .GetType("Lembos.ServiceDefaults.Data.MigrationHostedService`1")!
            .MakeGenericType(typeof(DbContext));

        var starting = service.GetMethod(nameof(IHostedLifecycleService.StartingAsync));
        var start = service.GetMethod(nameof(IHostedService.StartAsync));

        Assert.IsNotNull(starting);
        Assert.IsNotNull(start);

        // StartAsync is the no-op limb; StartingAsync is where the migration lives. Compared by body size
        // because there is no way to ask "does this method do the work" — but an empty Task.CompletedTask
        // return is unmistakably smaller than opening a scope, querying pending migrations and seeding.
        var startingBody = starting.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0;
        var startBody = start.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0;

        Assert.IsGreaterThan(
            startBody, startingBody,
            $"StartAsync ({startBody} bytes) is doing more than StartingAsync ({startingBody} bytes), which "
            + "means the migration moved back to the phase that runs alongside Kestrel.");
    }
}
