using System.Data.Common;
using Lembos.ServiceDefaults.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>How a service waits for a database that is still starting.</summary>
[TestClass]
public class DatabaseReachabilityTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    // Why: a Helm install starts a service beside its database, not after it. Ended at the first failure, the service
    // crash-looped until the database answered, and its log never said which host it was trying.
    [TestMethod]
    public async Task ADatabaseStillStarting_IsWaitedFor()
    {
        var attempts = 0;

        await DatabaseReachability.WaitAsync(
            _ => ++attempts < 3 ? throw new Failure(transient: true) : Task.CompletedTask,
            "postgres:5432", NullLogger.Instance, Patience, NoDelay, CancellationToken.None);

        Assert.AreEqual(3, attempts);
    }

    // Why: EF's retrying execution strategy reports a connection timeout wrapped in its own exception. Caught only bare,
    // it ended Identity at once after a node restart, five times, while the cluster's network came back.
    [TestMethod]
    public async Task ATransientFailureInsideAWrapper_IsWaitedFor()
    {
        var attempts = 0;

        await DatabaseReachability.WaitAsync(
            _ => ++attempts < 3
                ? throw new InvalidOperationException("An exception has been raised that is likely due to a transient failure.",
                    new Failure(transient: true))
                : Task.CompletedTask,
            "postgres:5432", NullLogger.Instance, Patience, NoDelay, CancellationToken.None);

        Assert.AreEqual(3, attempts);
    }

    // Why: a refused password or a missing database will not mend itself; waiting would only delay the message.
    [TestMethod]
    public async Task AFailureThatIsNotTransient_EndsTheWaitAtOnce()
    {
        var attempts = 0;

        await Assert.ThrowsExactlyAsync<Failure>(() => DatabaseReachability.WaitAsync(
            _ =>
            {
                attempts++;
                throw new Failure(transient: false);
            },
            "postgres:5432", NullLogger.Instance, Patience, NoDelay, CancellationToken.None));

        Assert.AreEqual(1, attempts);
    }

    // Why: a database that never comes is still reported, and the pod restarts, rather than waiting for ever.
    [TestMethod]
    public async Task OncePatienceRunsOut_TheFailureIsThrown()
    {
        await Assert.ThrowsExactlyAsync<Failure>(() => DatabaseReachability.WaitAsync(
            _ => throw new Failure(transient: true),
            "postgres:5432", NullLogger.Instance, TimeSpan.Zero, NoDelay, CancellationToken.None));
    }

    // Why: the log names where the service was looking, which the driver's own message did not; and a connection
    // string carries a password, which no log may.
    [TestMethod]
    [DataRow("Host=lembos-postgresql;Port=5432;Database=orchestrator;Username=lembos;Password=secret", "lembos-postgresql:5432")]
    [DataRow("Server=db.example.test;Database=identity;Password=secret", "db.example.test")]
    [DataRow("Data Source=:memory:", ":memory:")]
    [DataRow(null, "(no connection string)")]
    public void TheTarget_IsTheHostAndPort_AndNeverThePassword(string? connectionString, string described)
    {
        var target = DatabaseReachability.Describe(connectionString);

        Assert.AreEqual(described, target);
        Assert.DoesNotContain("secret", target);
    }

    private static Task NoDelay(TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;

    private sealed class Failure(bool transient) : DbException("Resource temporarily unavailable")
    {
        public override bool IsTransient => transient;
    }
}
