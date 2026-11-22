namespace Lembos.Core.Delivery;

public enum StepStatus
{
    Pending = 1,

    /// <summary>
    /// Reached, and held by something outside it — an approval owed, its destination's queue, a place another holds, a
    /// freeze, a suspension. The step records what holds it, so a reader sees why nothing moves (ADR012).
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="Pending"/>, a step not reached yet: that one waits on the work before it, this one on
    /// something nobody in the workflow controls.
    /// </remarks>
    Waiting = 2,

    Running = 3,
    Succeeded = 4,
    Failed = 5,

    /// <summary>
    /// A policy step that a person said no to, where it waited for approvals. The steps after it are cancelled
    /// (ADR012).
    /// </summary>
    Rejected = 6,

    /// <summary>
    /// Stopped because somebody cancelled the group while this phase was running (ADR012). Not <see cref="Failed"/>,
    /// because the tool did not go wrong. It was asked to stop.
    /// </summary>
    Cancelled = 7,

    /// <summary>
    /// Not done because a newer release of the same subject took its destination (ADR015). Not retried: the newer
    /// release is what goes there.
    /// </summary>
    Superseded = 8,

    Skipped = 9,

    /// <summary>
    /// Predefined, and nothing applied to it when it was reached: no policy asked for it, or the place it was for is
    /// gone. Marked, never removed, so what a workflow would have done stays readable (ADR012).
    /// </summary>
    Inactive = 10
}
