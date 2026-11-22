using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Retention.Configuration;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Retention.Hosting;

/// <summary>Registers the transcript sweep (ADR013).</summary>
/// <remarks>The execution worker composes it, because only its account may remove what retention made due.</remarks>
internal static class TranscriptRetentionRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddTranscriptRetention()
        {
            context.Worker
                .AddWorkflow<TranscriptRetentionWorkflow>()
                .AddScopedActivities<TranscriptRetentionActivities>();

            // Handed the queue the worker polls, so the schedule and the worker serving it cannot name different ones.
            var taskQueue = context.Worker.TaskQueue;
            context.ServiceCollection.AddSingleton<IHostedService>(services =>
                ActivatorUtilities.CreateInstance<SweepScheduler>(
                    services,
                    TranscriptRetentionWorkflow.Sweep(services.GetRequiredService<TranscriptRetentionConfig>()),
                    taskQueue));
        }
    }
}
