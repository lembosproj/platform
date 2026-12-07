using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lembos.ServiceDefaults.Temporal;

/// <summary>Holds a worker host's start until Temporal answers, and says what it is waiting for.</summary>
/// <remarks>
/// A Helm install starts the Worker beside Temporal, and a fresh install, or a Temporal restart, has the Worker up
/// first. Every queue's worker and the schedules it creates then failed at once on a refused connection, and the
/// host stopped: the pod restarted until Temporal was up, and each start left critical entries that named no cause
/// but a refused port. So the starting phase waits, before any hosted service starts, as a service waits for its
/// database. Past <see cref="Patience"/> the host gives up as it did, and the pod restarts.
/// <para>
/// Every failure is waited out, not only a refused connection: a certificate Temporal refuses fails the same way
/// at the end of the wait, with the reason in the warnings before it.
/// </para>
/// </remarks>
internal sealed class TemporalReachability(
    Func<CancellationToken, Task> check,
    string target,
    ILogger<TemporalReachability> logger,
    TimeSpan patience,
    Func<TimeSpan, CancellationToken, Task> delay) : IHostedLifecycleService
{
    /// <summary>How long a worker host waits for Temporal before it gives up and lets its pod restart.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(15);

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        var wait = FirstDelay;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await check(cancellationToken);

                if (attempt > 1)
                    logger.LogInformation("Reached Temporal at {Target} after {Attempts} attempts.", target, attempt);

                return;
            }
            catch (Exception failure) when (failure is not OperationCanceledException && waited.Elapsed + wait < patience)
            {
                logger.LogWarning(
                    "Cannot reach Temporal at {Target} yet: {Reason} Trying again in {Delay}.",
                    target, failure.Message, wait);

                await delay(wait, cancellationToken);
                wait = wait * 2 < LongestDelay ? wait * 2 : LongestDelay;
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
