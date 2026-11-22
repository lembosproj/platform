using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Sweeps;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Retention.Hosting;

/// <summary>Registers the drift check retention sweep (ADR005).</summary>
/// <remarks>The execution worker composes it, because its account may remove what retention has made due.</remarks>
internal static class DriftCheckRetentionRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddDriftCheckRetention()
        {
            context.Worker
                .AddWorkflow<DriftCheckRetentionWorkflow>()
                .AddScopedActivities<DriftCheckRetentionActivities>();

            // Handed the queue the worker polls, so the schedule and the worker serving it cannot name different ones.
            var taskQueue = context.Worker.TaskQueue;
            context.ServiceCollection.AddSingleton<IHostedService>(services =>
                ActivatorUtilities.CreateInstance<SweepScheduler>(services, DriftCheckRetentionWorkflow.Sweep(), taskQueue));
        }
    }
}
