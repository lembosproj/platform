using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Checks.Hosting;

/// <summary>The two halves of a connection check: the routing workflow, and each fleet's work (ADR018).</summary>
internal static class ConnectionCheckRegistration
{
    extension(QueueWorkerContext context)
    {
        /// <remarks>
        /// Composed by the execution worker on the tool-neutral queue, because deciding which fleet does the work needs
        /// no binary. The steps it does not reach are ended by the activities every workflow there shares
        /// (<see cref="WorkflowStepEndings"/>).
        /// </remarks>
        public void AddCheckConnectionWorkflow() =>
            context.Worker
                .AddWorkflow<CheckConnectionWorkflow>()
                .AddScopedActivities<ConnectionCheckRouting>();

        /// <summary>
        /// The steps' work, composed by a fleet's check worker. A check fetches what a tool step would, with the same
        /// fetchers and probes.
        /// </summary>
        public void AddConnectionCheckSteps()
        {
            ToolServices.Register(context);
            context.Worker.AddScopedActivities<ConnectionCheckActivities>();
        }
    }
}
