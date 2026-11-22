using Temporalio.Activities;
using Temporalio.Api.Enums.V1;
using Temporalio.Client;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows;

/// <summary>Cancels the workflows that still run, and waits for them to close (ADR012).</summary>
internal interface IWorkflowCancellation
{
    /// <returns>How many of the workflows were running and had to be stopped.</returns>
    Task<int> CancelAndWaitAsync(IReadOnlyList<string> workflowIds, CancellationToken ct);
}

/// <summary>
/// Cancels workflows through the Temporal client of the activity that asks, and waits for each to close.
/// </summary>
/// <remarks>
/// Cancelled rather than terminated, because terminating leaves the tool running with nobody recording it (see ADR012).
/// It waits, because ending a step's record before its tool has stopped would say cancelled while the tool still
/// writes. The wait ends however the workflow closes: cancelled, completed before the cancel reached it, or failed.
/// </remarks>
internal sealed class TemporalWorkflowCancellation(ILogger<TemporalWorkflowCancellation> logger) : IWorkflowCancellation
{
    public async Task<int> CancelAndWaitAsync(IReadOnlyList<string> workflowIds, CancellationToken ct)
    {
        var client = ActivityExecutionContext.Current.TemporalClient;
        var stopping = new List<WorkflowHandle>();

        foreach (var workflowId in workflowIds)
        {
            var handle = client.GetWorkflowHandle(workflowId);

            try
            {
                var description = await handle.DescribeAsync(
                    new WorkflowDescribeOptions { Rpc = new RpcOptions { CancellationToken = ct } });

                if (description.Status != WorkflowExecutionStatus.Running)
                    continue;

                await handle.CancelAsync(new WorkflowCancelOptions { Rpc = new RpcOptions { CancellationToken = ct } });

                stopping.Add(handle);
            }
            catch (RpcException missing) when (missing.Code == RpcException.StatusCode.NotFound)
            {
                // Never started, or closed between the look and the cancel. Nothing to wait for.
            }
        }

        foreach (var handle in stopping)
        {
            try
            {
                await handle.GetResultAsync(rpcOptions: new RpcOptions { CancellationToken = ct });
            }
            catch (Exception ended) when (!ct.IsCancellationRequested)
            {
                // Cancelled or failed is the expected way out; what matters is that it has closed.
                logger.LogDebug(ended, "Workflow {WorkflowId} has closed.", handle.Id);
            }
        }

        return stopping.Count;
    }
}
