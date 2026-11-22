using Lembos.Orchestrator.GraphQL.Client.Internal;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>Why an instance step group's half went no further, as the person reading the group is told.</summary>
/// <remarks>
/// One place for every reason, so a step the work does not reach always says why. What each half does next is decided
/// in <see cref="InstanceStepGroupMoveResolver"/>.
/// </remarks>
internal static class StepReasons
{
    /// <summary>The attempt or the group ended, or is gone, so no step is left to report on.</summary>
    public const string Ended = "The group is no longer running.";

    /// <summary>A person asked the group to stop while a step ran. Its cancel workflow ends the group.</summary>
    public const string Stopping = "A person asked the group to stop.";

    public const string NotResolved = "What its tool works from was not resolved.";

    public const string NothingToApply = "Nothing was left to apply.";

    /// <summary>
    /// A teardown's change is done, or was skipped because nothing was left to destroy or uninstall. Its tool has
    /// nothing to do, and ending the instance is the Orchestrator's work.
    /// </summary>
    public const string NothingToTakeAway = "Nothing was left to take away.";

    public const string NotApplied = "Nothing was changed: the plan made again was not the one that was approved.";

    public const string NotPrepared = "It could not be prepared. Its step says why.";

    public static string NoFleet(BlueprintToolType tool) => $"No fleet runs {tool}.";

    public static string OtherTool(BlueprintToolType tool) =>
        $"It was prepared for another tool than {tool}, which its group names. Ask for it again.";

    /// <summary>
    /// Why the group goes no further than its first step. Null once that step resolved what its tool works from. When
    /// the Orchestrator refused, the reason is the step's error.
    /// </summary>
    public static string? Unresolved(InstanceStepGroupSnapshot? group) => group switch
    {
        null or { Running: false } => Ended,
        { IsStopping: true } => Stopping,
        { Resolved: not null } => null,
        { } read when read.Step(StepKeys.Resolve) is { Status: StepStatus.Failed, Error: { } error } => error,
        _ => NotResolved
    };

    /// <summary>
    /// Why a teardown's instance is not ended now. The group ended or is stopping, or its change did not pass, so
    /// nothing reaches the step that ends it.
    /// </summary>
    public static string NotDecommissioned(InstanceStepGroupSnapshot? group) => group switch
    {
        null or { Running: false } => Ended,
        { IsStopping: true } => Stopping,
        _ => NotReached
    };

    /// <summary>
    /// Why the work may not start <paramref name="stepKey"/>; null when it may. A step that already ended was ended by
    /// a person or by the Orchestrator, and the work stops there without changing anything.
    /// </summary>
    public static string? EndedBefore(InstanceStepGroupSnapshot? group, string stepKey)
    {
        if (group is not { Running: true })
            return Ended;

        if (group.IsStopping)
            return Stopping;

        return group.Step(stepKey) switch
        {
            null => Ended,
            { Status: var status } when status.IsEnded() => $"Step '{stepKey}' had already ended as {status}.",
            _ => null
        };
    }

    public const string Killed =
        "Cancelled, but the tool did not stop within its grace period and was killed. What it left behind is not known: a "
        + "Terraform state may be behind what was built and its lock may still be held, and a Helm release may be left "
        + "pending until the next apply puts it right.";

    // ── The last sweep ──

    /// <summary>
    /// A step still pending once the half ended: a step before it failed, or the group went no further.
    /// </summary>
    public const string NotReached = "Not reached: a step before it did not pass.";

    /// <summary>
    /// A step whose work stopped without ending it, because its recording was lost or its worker is gone for good.
    /// </summary>
    public const string LeftRunning = "Its work stopped without ending it.";
}
