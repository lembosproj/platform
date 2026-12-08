using Temporalio.Activities;
using Temporalio.Api.Enums.V1;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// A tool's work stopped because the worker running it went away — restarted, scaled down, killed — rather than
/// because the tool failed or somebody cancelled it (ADR012).
/// </summary>
/// <remarks>
/// An interruption is told apart from a failure because the two call for opposite answers. A failed apply failed for
/// a reason that will happen again, and is left for a person. An interrupted one failed for no reason of its own, and
/// the next worker takes it up again.
/// <para>
/// It is recognised in three ways, because how a worker leaves decides which one reaches the workflow. The activity
/// reports it itself when it is told that the worker is shutting down. The SDK reports it when the worker's shutdown
/// window closes first. A worker killed outright leaves only a missed heartbeat behind. The heartbeat is sent beside
/// the tool, not by it, so a missed one means the process is gone.
/// </para>
/// </remarks>
internal static class ToolInterruption
{
    public const string ErrorType = "WorkerShutdown";

    public const string Reason = "The worker running it shut down before it finished.";

    /// <summary>How many times a tool's work is tried in all while only interruptions stop it.</summary>
    public const int MaxAttempts = 3;

    /// <summary>
    /// How long the next attempt waits when the activity reported the interruption itself. It reports only once its
    /// tool has stopped, so the wait is only for the next worker. A tool that was killed may have left its state lock
    /// held, and a longer wait would not release it: the lock shows it.
    /// </summary>
    public static readonly TimeSpan RetryAfterReported = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long the next attempt waits when only a missed heartbeat or the SDK's closed shutdown window says so. The
    /// tool may still be stopping then, so the wait is longer than the tool's grace period and the pod's termination
    /// grace: by its end the tool has stopped and released its state lock, or was killed.
    /// </summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(6);

    private const string SdkShutdownMessage = "Worker is shutting down";

    /// <summary>
    /// When an activity's token fired because its work was interrupted, how long until the workflow tries the work
    /// again. Null when somebody cancelled it, or for any other reason.
    /// </summary>
    /// <remarks>
    /// The step must say what the workflow will do. A lapsed heartbeat reaches the activity as a timeout, and the
    /// workflow reads that timeout as an interruption and tries again after <see cref="RetryAfter"/>. Recorded as a
    /// cancel, the step closed its group under that retry, and the group read as cancelled by nobody. The SDK names a
    /// heartbeat timeout and the start-to-close limit alike, so the time the activity has run tells them apart: only the
    /// first is an interruption.
    /// </remarks>
    /// <param name="startedAt">When the activity started, in UTC.</param>
    /// <param name="startToClose">The activity's start-to-close limit, if it has one.</param>
    /// <param name="now">The time the token fired, in UTC.</param>
    public static TimeSpan? RetryAfterCancel(
        ActivityCancelReason reason, DateTime startedAt, TimeSpan? startToClose, DateTime now) => reason switch
        {
            ActivityCancelReason.WorkerShutdown => RetryAfterReported,
            ActivityCancelReason.Timeout when startToClose is not { } limit || now - startedAt < limit => RetryAfter,
            _ => null
        };

    /// <summary>How long the next attempt waits after <paramref name="error"/>, which <see cref="Is"/> says is one.</summary>
    public static TimeSpan RetryDelay(Exception error) => IsReported(error) ? RetryAfterReported : RetryAfter;

    private static bool IsReported(Exception error)
    {
        for (var cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is ApplicationFailureException { ErrorType: ErrorType })
                return true;
        }

        return false;
    }

    public static bool Is(Exception error)
    {
        for (var cause = error; cause is not null; cause = cause.InnerException)
        {
            switch (cause)
            {
                case ApplicationFailureException { ErrorType: ErrorType }:
                case TimeoutFailureException { TimeoutType: TimeoutType.Heartbeat }:
                case FailureException failure when failure.Message.StartsWith(SdkShutdownMessage, StringComparison.Ordinal):
                    return true;
            }
        }

        return false;
    }
}
