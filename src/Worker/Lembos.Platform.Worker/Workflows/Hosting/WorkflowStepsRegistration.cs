using Lembos.Platform.Worker.Hosting;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Hosting;

internal static class WorkflowStepsRegistration
{
    extension(QueueWorkerContext context)
    {
        /// <summary>
        /// Registers the activities that end the steps a workflow's work does not reach, for every workflow the worker
        /// composes: a check, an inspect, an instance step group.
        /// </summary>
        /// <remarks>
        /// The worker that serves those workflows composes them once, not each workflow, because a queue serves an
        /// activity under one name only once and the workflows share these.
        /// </remarks>
        public void AddWorkflowStepEndings() =>
            context.Worker.AddScopedActivities<WorkflowStepEndings>();
    }
}
