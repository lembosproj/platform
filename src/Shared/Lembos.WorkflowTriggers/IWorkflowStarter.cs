using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Exceptions;

namespace Lembos.WorkflowTriggers;

/// <summary>How a trigger becomes a running workflow.</summary>
/// <remarks>
/// A port over the one Temporal call the dispatcher makes. It turns a duplicate start into a <em>value</em>
/// rather than an exception. "Already started" is the expected outcome of a retry after a crash between starting
/// and deleting. If that normal path were a caught exception, the code would read as though it were an error.
/// The port also lets a test check the dispatcher's bookkeeping without a Temporal server: what is deleted, what
/// is kept and what is counted.
/// </remarks>
public interface IWorkflowStarter
{
    /// <summary>Starts <paramref name="trigger"/>'s workflow, or reports that it is already running.</summary>
    Task<WorkflowStartOutcome> StartAsync(
        WorkflowTrigger trigger,
        string taskQueue,
        object argument,
        CancellationToken cancellationToken);
}

/// <summary>What happened when a trigger was dispatched.</summary>
public enum WorkflowStartOutcome
{
    /// <summary>Temporal accepted a new execution.</summary>
    Started,

    /// <summary>
    /// An execution with this id already exists.
    /// </summary>
    /// <remarks>
    /// Success, not conflict. A workflow id derived from the trigger row reaches this only when a previous attempt
    /// started the work and died before deleting the row. A workflow id given to
    /// <see cref="WorkflowTrigger.Create"/> also reaches this when an earlier trigger already started that
    /// workflow. Either way Temporal now owns the work, and that is the only thing the row was tracking.
    /// </remarks>
    AlreadyStarted
}

/// <summary>The implementation that calls Temporal.</summary>
internal sealed class TemporalWorkflowStarter(ITemporalClient client) : IWorkflowStarter
{
    public async Task<WorkflowStartOutcome> StartAsync(
        WorkflowTrigger trigger,
        string taskQueue,
        object argument,
        CancellationToken cancellationToken)
    {
        try
        {
            await client.StartWorkflowAsync(
                trigger.WorkflowType,
                [argument],
                new WorkflowOptions(id: trigger.WorkflowId, taskQueue: taskQueue)
                {
                    // A closed workflow with this id is the same work already done, not a reason to do it
                    // again. The default allows a duplicate once the first has closed, which is harmless for
                    // an id derived from the row but would re-run a plan whose id is derived from the group.
                    IdReusePolicy = WorkflowIdReusePolicy.RejectDuplicate,
                    Rpc = new RpcOptions { CancellationToken = cancellationToken }
                });

            return WorkflowStartOutcome.Started;
        }
        catch (WorkflowAlreadyStartedException)
        {
            return WorkflowStartOutcome.AlreadyStarted;
        }
    }
}
