using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Hosting.Authentication;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.ServiceDefaults.Temporal;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Hosting;

internal static class QueueWorkerExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Registers every worker: one Temporal worker per queue, one service account per identity.
        /// </summary>
        /// <remarks>
        /// The checks run first and report every failure together. A deployment that left out one worker's key has
        /// often left out another's, and each restart brings Postgres, Redis and Temporal up first.
        /// </remarks>
        public void AddQueueWorkers(IReadOnlyList<IQueueWorker> workers, WorkerConfiguration config)
        {
            Validate(workers, config.Identity);

            // Distinct, because two workers may legitimately share an identity — a family split across two
            // queues for throughput is still one authority — and registering the same account twice would
            // leave two sources each minting and caching their own token for it.
            foreach (var account in workers.Select(worker => worker.ServiceAccount).DistinctBy(a => a.ClientId))
                builder.Services.AddServiceAccount(account, config.Identity);

            // Registered once, by the host, because the generated client is a single type with a single
            // pipeline — and several workers call the Orchestrator as different accounts. Configured per
            // worker, each would have chained its own token handler onto that one pipeline and the identity
            // a call carried would be decided by the order they ran in. The handler reads the account from
            // the scope each worker's interceptor establishes instead.
            builder.Services.AddOrchestratorInternalGraphQLClient(
                config.Services.OrchestratorInternal,
                client => client.AddHttpMessageHandler(ScopedServiceAccountHandler.Create));

            builder.Services.TryAddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<ScheduledWorkTelemetry>();
            builder.Services.AddSingleton<ToolStepTelemetry>();
            builder.Services.AddOpenTelemetry()
                .WithMetrics(metrics => metrics.AddMeter(ScheduledWorkTelemetry.MeterName));

            foreach (var worker in workers)
            {
                // Every activity on this queue acts as this worker's account, which is what makes the
                // identity a property of the fleet rather than of what an activity author remembered.
                var temporal = builder.AddTemporalWorker(
                    worker.TaskQueue,
                    configure: null,
                    new ServiceAccountInterceptor(worker.ServiceAccount));

                // Appended, after the list AddTemporalWorker assigns: this one needs the container's telemetry.
                temporal.ConfigureOptions()
                    .Configure<ScheduledWorkTelemetry>((options, telemetry) =>
                        options.Interceptors = [.. options.Interceptors ?? [], new ScheduledWorkInterceptor(telemetry)]);

                worker.Register(new QueueWorkerContext(
                    builder,
                    temporal,
                    worker.ServiceAccount,
                    config.Services));
            }
        }
    }

    private static void Validate(IReadOnlyList<IQueueWorker> workers, ServiceAccountsConfig identity)
    {
        var failures = new List<string>();

        // A queue served by two workers is not a throughput arrangement, it is a mistake with the shape of
        // one: Temporal routes a task to whichever worker polls first, so the two workers' activities would
        // run under whichever service account happened to win. That is precisely the separation the worker
        // exists to enforce, failing silently and intermittently.
        foreach (var collision in workers.GroupBy(worker => worker.TaskQueue).Where(group => group.Count() > 1))
        {
            failures.Add(
                $"The '{collision.Key}' task queue is served by {collision.Count()} workers "
                + $"({string.Join(", ", collision.Select(worker => worker.GetType().Name))}). A queue belongs "
                + "to one worker, because a task is routed to whichever worker polls for it first — sharing "
                + "one means the identity an activity runs as is decided by a race.");
        }

        foreach (var worker in workers.Where(worker => identity.PrivateKeyFor(worker.ServiceAccount) is null))
        {
            failures.Add(
                $"{worker.GetType().Name} runs as the '{worker.ServiceAccount.ClientId}' service account and "
                + $"no private key was supplied at {ServiceAccountsConfig.SectionName}:Keys:"
                + $"{worker.ServiceAccount.ClientId}. The app host sends it; without one this worker can "
                + "obtain no token and every call it makes is refused.");
        }

        if (failures.Count is 0)
            return;

        throw new InvalidOperationException(
            $"This host's workers are not configured correctly:{Environment.NewLine}"
            + string.Join(Environment.NewLine, failures.Select(failure => $"  - {failure}")));
    }
}
