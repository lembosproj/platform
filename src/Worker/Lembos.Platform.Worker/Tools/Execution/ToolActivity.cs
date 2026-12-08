using Temporalio.Activities;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// What every tool's activity does around the tool: keeps the activity alive, and ends the work when a cancel stops
/// it.
/// </summary>
/// <remarks>
/// <b>The activity ends the work because only it knows how the tool stopped</b> (ADR012). A tool that was interrupted
/// and exited is a cancel. A tool that ignored the interrupt and was killed is a failure. By the time anything else
/// hears of it, that difference is lost: all it hears is "the activity was cancelled".
/// <para>
/// This is only for a cancel that somebody asked for. A worker that shuts down also fires the token, and interrupts
/// the tool the same way. But nobody cancelled that work, and nothing about it failed. It is reported as interrupted,
/// and the workflow takes it up again on the next worker (<see cref="ToolInterruption"/>). A lapsed heartbeat fires the
/// token too, once Temporal has timed the activity out. What the activity throws then is never read, and its step says
/// interrupted, as the workflow's retry expects.
/// </para>
/// </remarks>
internal static class ToolActivity
{
    /// <param name="cancelled">What ends the work once a cancel that somebody asked for has stopped its tool.</param>
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> work, Func<OperationCanceledException, Task> cancelled)
    {
        var context = ActivityExecutionContext.Current;
        var ct = context.CancellationToken;

        try
        {
            return await ToolStepRecorder.HeartbeatingAsync(() => work(ct));
        }
        catch (OperationCanceledException stopped)
            when (context.CancelReason == ActivityCancelReason.CancelRequested)
        {
            await cancelled(stopped);
            throw;
        }
        catch (OperationCanceledException stopped)
            when (context.CancelReason == ActivityCancelReason.WorkerShutdown)
        {
            throw new ApplicationFailureException(ToolInterruption.Reason, stopped, ToolInterruption.ErrorType);
        }
    }
}
