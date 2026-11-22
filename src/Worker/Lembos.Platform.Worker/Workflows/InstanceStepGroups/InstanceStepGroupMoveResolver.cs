using System.Diagnostics.CodeAnalysis;
using Lembos.Orchestrator.GraphQL.Client.Internal;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>What the apply half does with a group, given its current state.</summary>
internal enum ApplyHalfMove
{
    /// <summary>
    /// Nothing: the group ended or is stopping, its approval has not passed, or its apply half is done.
    /// </summary>
    Stop,

    /// <summary>Plan again, change the instance if the plan is the approved one, then read what it published.</summary>
    Apply,

    /// <summary>
    /// Read what the instance published, or have the Orchestrator end a teardown's instance. The change is done, or was
    /// skipped because there was nothing to change.
    /// </summary>
    Read
}

/// <summary>The decisions each half of an instance step group makes from what the group's steps came to.</summary>
internal static class InstanceStepGroupMoveResolver
{
    public static bool PolicyIsDue([NotNullWhen(true)] InstanceStepGroupSnapshot? group) =>
        group is { Running: true, IsStopping: false }
        && group.Step(StepKeys.Policy) is { } policy && !policy.Status.IsEnded()
        && group.Step(group.PlanningStep) is { } planning && planning.Status.HasPassed();

    /// <summary>
    /// What the apply half does with the group now. It does nothing until its policy step passed, and nothing once the
    /// reading step ended.
    /// </summary>
    /// <remarks>
    /// A change left running is applied again: its worker went away, and the half puts the step back before it plans
    /// again.
    /// </remarks>
    public static ApplyHalfMove ApplyMoveOf(InstanceStepGroupSnapshot? group)
    {
        if (group is not { Running: true, IsStopping: false }
            || group.Step(StepKeys.Policy) is not { } policy || !policy.Status.HasPassed()
            || group.Step(group.ReadingStep) is not { } reading || reading.Status.IsEnded())
        {
            return ApplyHalfMove.Stop;
        }

        return group.Step(group.ChangingStep)?.Status switch
        {
            StepStatus.Pending or StepStatus.Running => ApplyHalfMove.Apply,
            StepStatus.Skipped or StepStatus.Succeeded => ApplyHalfMove.Read,
            _ => ApplyHalfMove.Stop
        };
    }

    public static bool DecommissionIsDue([NotNullWhen(true)] InstanceStepGroupSnapshot? group) =>
        group is { IsTeardown: true } && ApplyMoveOf(group) == ApplyHalfMove.Read;
}
