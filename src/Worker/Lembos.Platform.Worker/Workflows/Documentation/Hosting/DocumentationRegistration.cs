using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Documentation.Hosting;

/// <summary>A documentation read's two halves: the workflow and its ending, and the fleet's reading.</summary>
internal static class DocumentationRegistration
{
    extension(QueueWorkerContext context)
    {
        /// <summary>The read workflow, on the tool-neutral queue, with the activity that ends a read that broke.</summary>
        public void AddReadDocumentationWorkflow() =>
            context.Worker
                .AddWorkflow<ReadDocumentationWorkflow>()
                .AddScopedActivities<DocumentationEndings>();

        /// <summary>The reading, on a fleet's check worker. It checks out with the fetchers a tool step uses.</summary>
        public void AddDocumentationReads()
        {
            ToolServices.Register(context);
            context.Worker.AddScopedActivities<DocumentationActivities>();
        }
    }
}
