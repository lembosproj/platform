using Lembos.Core.Configuration;

namespace Lembos.WorkflowTriggers;

/// <summary>What a deployment may vary about dispatching.</summary>
/// <remarks>
/// It is validated like every other shared section: it returns messages rather than throwing one exception per
/// problem. A misconfigured host then reports all of its problems at once, instead of one problem per restart.
/// </remarks>
public sealed class WorkflowTriggerOptions : IValidatableConfig
{
    /// <summary>The configuration section the app host distributes.</summary>
    public const string SectionName = "WorkflowTriggers";

    /// <summary>
    /// Whether this process dispatches, as opposed to only writing triggers.
    /// </summary>
    /// <remarks>
    /// The dispatcher is a plain hosted service with no dependency on the web pipeline. Turning this off in the
    /// API replicas and on in a separate replica set of the same image moves dispatch to its own process without a
    /// code change. It is on by default, because in a deployment where no process dispatches, nothing syncs and
    /// nothing reports it.
    /// </remarks>
    public bool Enabled { get; set; } = true;

    /// <summary>How long to wait after a pass that found nothing.</summary>
    /// <remarks>
    /// Only an idle dispatcher waits. After a pass that claimed a full batch, the next pass starts at once, so a
    /// burst of triggers is dispatched as fast as Temporal accepts them, not at the pace of this interval.
    /// </remarks>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How many triggers one pass claims.</summary>
    public int BatchSize { get; set; } = 32;

    /// <summary>
    /// How long a claimed trigger stays claimed.
    /// </summary>
    /// <remarks>
    /// It is the longest time a trigger waits after the process that claimed it dies. So it should be well longer
    /// than a workflow start takes, and well shorter than a person is willing to wait.
    /// </remarks>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The first retry delay after a failed start.</summary>
    public TimeSpan InitialRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The ceiling the retry delay doubles up to.</summary>
    public TimeSpan MaximumRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Appended to every trigger's task queue at dispatch, for tests only.
    /// </summary>
    /// <remarks>
    /// The integration harnesses isolate runs by giving each run its own task queue. But the code that enqueues a
    /// trigger writes its queue from a constant shared with the Worker. This suffix lets a harness point its own
    /// dispatcher at its own worker without making the queue a setting for everyone. The queue must not become
    /// such a setting, because both ends of a queue have to agree and one of them is in another process.
    /// </remarks>
    public string? TaskQueueSuffix { get; set; }

    /// <inheritdoc />
    public IEnumerable<string> Validate()
    {
        if (PollInterval <= TimeSpan.Zero)
            yield return $"{SectionName}:{nameof(PollInterval)} is {PollInterval}; nothing would ever be dispatched.";

        if (BatchSize <= 0)
            yield return $"{SectionName}:{nameof(BatchSize)} is {BatchSize}; no trigger would ever be claimed.";

        if (LeaseDuration <= TimeSpan.Zero)
        {
            yield return
                $"{SectionName}:{nameof(LeaseDuration)} is {LeaseDuration}; a claim would expire before the "
                + "workflow it claimed could be started, so every trigger would be dispatched repeatedly.";
        }

        if (InitialRetryDelay <= TimeSpan.Zero)
        {
            yield return
                $"{SectionName}:{nameof(InitialRetryDelay)} is {InitialRetryDelay}; a failing trigger would "
                + "be retried without pause.";
        }

        if (MaximumRetryDelay < InitialRetryDelay)
        {
            yield return
                $"{SectionName}:{nameof(MaximumRetryDelay)} is {MaximumRetryDelay}, which is less than "
                + $"{nameof(InitialRetryDelay)} at {InitialRetryDelay}; the cap would shorten the first retry "
                + "rather than bound the last.";
        }
    }
}
