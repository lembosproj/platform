using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Liveness.Configuration;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Liveness.Hosting;

/// <summary>
/// The liveness sweep (ADR012): a group execution whose workflows have all closed without reporting is settled, not
/// left running for ever.
/// </summary>
/// <remarks>The execution worker composes it, because its account is the one that settles a group.</remarks>
internal static class LivenessRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddGroupLiveness()
        {
            context.Worker
                .AddWorkflow<GroupLivenessWorkflow>()
                .AddScopedActivities<GroupLivenessActivities>();

            // Handed the queue the worker polls, so the schedule and the worker serving it cannot name different ones.
            var taskQueue = context.Worker.TaskQueue;
            context.ServiceCollection.AddSingleton<IHostedService>(services =>
                ActivatorUtilities.CreateInstance<SweepScheduler>(
                    services,
                    GroupLivenessWorkflow.Sweep(services.GetRequiredService<LivenessConfig>()),
                    taskQueue));
        }
    }
}
