using Temporalio.Worker.Interceptors;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Hosting;

/// <summary>
/// Tells <see cref="ScheduledWorkTelemetry"/> how each workflow this worker runs ended.
/// </summary>
/// <remarks>
/// It wraps the run method because a failure the workflow does not catch, such as an activity whose retries are used
/// up, is only seen out here. Nothing is recorded during a replay, because the ending was reported when it first
/// happened, by the pod that ran it.
/// </remarks>
internal sealed class ScheduledWorkInterceptor(ScheduledWorkTelemetry telemetry) : IWorkerInterceptor
{
    public WorkflowInboundInterceptor InterceptWorkflow(WorkflowInboundInterceptor next) =>
        new Inbound(next, telemetry);

    private sealed class Inbound(WorkflowInboundInterceptor next, ScheduledWorkTelemetry telemetry)
        : WorkflowInboundInterceptor(next)
    {
        public override async Task<object?> ExecuteWorkflowAsync(ExecuteWorkflowInput input)
        {
            object? result;

            try
            {
                result = await base.ExecuteWorkflowAsync(input);
            }
            // Continuing as new is one run handing over to the next, not a failure.
            catch (Exception exception) when (exception is not ContinueAsNewException && !Workflow.Unsafe.IsReplaying)
            {
                telemetry.Failed(input.Instance);
                throw;
            }

            if (!Workflow.Unsafe.IsReplaying)
                telemetry.Ended(input.Instance, result);

            return result;
        }
    }
}
