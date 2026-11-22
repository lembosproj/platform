using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Inspection.Hosting;

/// <summary>An inspect's two halves: the workflow that routes its reading, and each fleet's reading (ADR018).</summary>
internal static class InspectionRegistration
{
    extension(QueueWorkerContext context)
    {
        /// <summary>The inspect workflow, on the tool-neutral queue: choosing the fleet needs no binary.</summary>
        public void AddInspectWorkflow() =>
            context.Worker
                .AddWorkflow<InspectWorkflow>()
                .AddScopedActivities<InspectRouting>();

        /// <summary>The reading, on a fleet's check worker. It fetches with the fetchers a tool step uses.</summary>
        public void AddInspectSteps()
        {
            ToolServices.Register(context);
            context.ServiceCollection.TryAddScoped<SourceInterfaceReader>();
            context.Worker.AddScopedActivities<InspectActivities>();
        }
    }
}
