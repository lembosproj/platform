using Lembos.Core.Authorization;
using Lembos.Platform.Worker.Workflows.Checks.Hosting;
using Lembos.Platform.Worker.Workflows.Documentation.Hosting;
using Lembos.Platform.Worker.Workflows.Inspection.Hosting;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// Answers the connection checks and inspects for one tool's fleet, on a queue of their own beside that tool's queue.
/// </summary>
/// <remarks>
/// A check has to run on the fleet whose network and identity a tool step would use (ADR018). That fleet's tool queue
/// keeps its activity slots for tool steps (ADR012), and Temporal reserves a slot before it knows which activity
/// arrives. A check sent there would wait for whatever apply held the slot, so the checks get a queue of their own.
/// <para>
/// Host it wherever the tool's worker runs. A fleet that serves a tool's queue but not its check queue leaves every
/// check of what that tool reaches waiting with nothing to serve it.
/// </para>
/// </remarks>
internal sealed class CheckWorker(string taskQueue) : IQueueWorker
{
    /// <summary>
    /// How many checks and inspects this worker answers at once, together.
    /// </summary>
    /// <remarks>
    /// Each one costs the pod little: seconds of network wait and at most one fetched commit or layer. The bound is the
    /// default step ceiling, because seeding asks for a check of every version at once, and versions of one blueprint
    /// write to the same aggregate. More at once means more collisions for Temporal's retry to resolve.
    /// </remarks>
    internal const int MaxConcurrentChecks = 4;

    public string TaskQueue => taskQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.ExecutionAgent;

    public void Register(QueueWorkerContext context)
    {
        context.Worker.ConfigureOptions(options => options.MaxConcurrentActivities = MaxConcurrentChecks);

        context.AddConnectionCheckSteps();

        // An inspect fetches what a check does, from the same fleet and for the same reason, and must not wait for a
        // tool step any more than a check may.
        context.AddInspectSteps();

        // A documentation read is the same fetch from Git. It is sent to the module fleet's queue, and served on both
        // so a deployment that splits the fleets differently loses nothing.
        context.AddDocumentationReads();
    }
}
