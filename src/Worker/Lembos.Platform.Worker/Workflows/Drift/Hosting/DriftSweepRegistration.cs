using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Drift.Configuration;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Drift.Hosting;

/// <summary>
/// The drift sweep (ADR005): each live placement is checked for drift once its latest check is older than the interval.
/// </summary>
internal static class DriftSweepRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddDriftSweep(DriftSweepConfig config)
        {
            context.ServiceCollection.AddSingleton(config);
            context.Worker
                .AddWorkflow<DriftSweepWorkflow>()
                .AddScopedActivities<DriftSweepActivities>();

            // Handed the queue the worker polls, so the schedule and the worker serving it cannot name different ones.
            var taskQueue = context.Worker.TaskQueue;
            context.ServiceCollection.AddSingleton<IHostedService>(services =>
                ActivatorUtilities.CreateInstance<SweepScheduler>(services, DriftSweepWorkflow.Sweep(config), taskQueue));
        }
    }
}
