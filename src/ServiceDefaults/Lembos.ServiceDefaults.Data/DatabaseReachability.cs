using System.Data.Common;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Lembos.ServiceDefaults.Data;

/// <summary>Waits for a database that is still starting, and says which one it is waiting for.</summary>
/// <remarks>
/// Aspire starts a service only once its database answers; a Helm install starts them together. A database still
/// starting, or a name that does not resolve yet, then ended the service at once with a message that named no host
/// (found in the AKS install test of 1.0.0-rc.1, where the cause was a name lookup the network policy blocked). So a
/// transient failure is tried again until <see cref="Patience"/> runs out, each time naming the host. Any other
/// failure, a refused password or a schema the service was not built for, still ends the service at once.
/// <para>
/// A transient failure is recognised inside the exceptions that wrap it too. EF's retrying execution strategy reports a
/// connection timeout as an <see cref="InvalidOperationException"/> around the driver's, so a wait that knew only the
/// driver's ended every service at once after a node restart (found in the AKS install test of 1.0.0-rc.3).
/// </para>
/// </remarks>
internal static class DatabaseReachability
{
    /// <summary>How long a service waits for its database before it gives up and lets its pod restart.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(15);

    public static async Task WaitAsync(
        Func<CancellationToken, Task> open,
        string target,
        ILogger logger,
        TimeSpan patience,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        var wait = FirstDelay;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await open(cancellationToken);

                if (attempt > 1)
                    logger.LogInformation("Reached the database at {Target} after {Attempts} attempts.", target, attempt);

                return;
            }
            catch (Exception failure) when (TransientIn(failure) is { } transient && waited.Elapsed + wait < patience)
            {
                logger.LogWarning(
                    "Cannot reach the database at {Target} yet: {Reason} Trying again in {Delay}.",
                    target, transient.Message, wait);

                await delay(wait, cancellationToken);
                wait = wait * 2 < LongestDelay ? wait * 2 : LongestDelay;
            }
        }
    }

    private static DbException? TransientIn(Exception? failure)
    {
        for (; failure is not null; failure = failure.InnerException)
        {
            if (failure is DbException { IsTransient: true } transient)
                return transient;
        }

        return null;
    }

    /// <summary>The host and port a connection string names, and nothing else from it: never a password.</summary>
    public static string Describe(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return "(no connection string)";

        var parts = new DbConnectionStringBuilder();

        try
        {
            parts.ConnectionString = connectionString;
        }
        catch (ArgumentException)
        {
            return "(an unreadable connection string)";
        }

        var host = Value(parts, "Host") ?? Value(parts, "Server") ?? Value(parts, "Data Source") ?? "(no host)";
        return Value(parts, "Port") is { } port ? $"{host}:{port}" : host;
    }

    private static string? Value(DbConnectionStringBuilder parts, string key) =>
        parts.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } text ? text : null;
}
