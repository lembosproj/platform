using Lembos.Core.Execution;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Documentation;

internal static class DocumentationActivityOptions
{
    /// <summary>Recording why a read could not finish. Retried for a few minutes, because nothing else ends the read.</summary>
    public static readonly ActivityOptions Bookkeeping = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 10, MaximumInterval = TimeSpan.FromMinutes(1) }
    };

    /// <summary>The checkout, the reading of the folder and the sending of its files.</summary>
    /// <remarks>
    /// Long enough to clone a large repository and send fifty megabytes. Retried only a little, because the activity
    /// itself records what the source answers: a retry means the Orchestrator was unreachable or the worker died. Well
    /// inside the half hour after which the Orchestrator takes a read for lost.
    /// </remarks>
    public static readonly ActivityOptions Read = new()
    {
        TaskQueue = PlatformWorkflows.ModuleCheckQueue,
        StartToCloseTimeout = TimeSpan.FromMinutes(5),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 3 }
    };
}

/// <summary>
/// Runs one read of an entity's documentation: checks its folder out at the ref through source access, and sends the
/// pages and images to the Orchestrator, which keeps them as the snapshot shown (ADR018).
/// </summary>
/// <remarks>
/// <para>
/// <b>On the module fleet's check queue.</b> A module fleet fetches from Git for every Terraform check, with the
/// credentials source access issues, and its check queue never waits for a tool step. A documentation read is the
/// same fetch.
/// </para>
/// <para>
/// One activity checks out, reads and sends, because the checkout needs a credential, which must never be an
/// activity's argument or result. A read that cannot finish is still recorded as failed, so the documentation never
/// reads as being read for ever.
/// </para>
/// </remarks>
[Workflow]
public class ReadDocumentationWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(ReadDocumentationRequest request)
    {
        try
        {
            await Workflow.ExecuteActivityAsync(
                (DocumentationActivities activities) => activities.ReadAsync(request),
                DocumentationActivityOptions.Read);

            return "Read.";
        }
        catch (ActivityFailureException failure)
        {
            var error = WorkflowStepRecorder.Describe(failure);

            await Workflow.ExecuteActivityAsync(
                (DocumentationEndings endings) => endings.FailAsync(request, error),
                DocumentationActivityOptions.Bookkeeping);

            return error;
        }
    }
}
