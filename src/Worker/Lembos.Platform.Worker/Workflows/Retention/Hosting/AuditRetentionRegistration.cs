using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Retention.Configuration;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Retention.Hosting;

/// <summary>Registers the audit sweep (ADR003).</summary>
/// <remarks>The execution worker composes it, because only its account may remove what retention made due.</remarks>
internal static class AuditRetentionRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddAuditRetention()
        {
            context.Worker
                .AddWorkflow<AuditRetentionWorkflow>()
                .AddScopedActivities<AuditRetentionActivities>();

            // Handed the queue the worker polls, so the schedule and the worker serving it cannot name different ones.
            var taskQueue = context.Worker.TaskQueue;
            context.ServiceCollection.AddSingleton<IHostedService>(services =>
                ActivatorUtilities.CreateInstance<SweepScheduler>(
                    services,
                    AuditRetentionWorkflow.Sweep(services.GetRequiredService<AuditRetentionConfig>()),
                    taskQueue));
        }
    }
}
