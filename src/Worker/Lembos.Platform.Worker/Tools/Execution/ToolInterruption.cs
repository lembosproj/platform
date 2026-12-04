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
