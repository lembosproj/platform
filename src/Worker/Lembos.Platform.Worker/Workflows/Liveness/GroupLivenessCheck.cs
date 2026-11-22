namespace Lembos.Platform.Worker.Workflows.Liveness;

public enum WorkflowState
{
    /// <summary>Open: something is still running the group, however quiet the record is.</summary>
    Running,

    Closed,

    /// <summary>Never started, or closed so long ago that its history has been purged.</summary>
    NotFound
}

public enum LivenessVerdict
{
    LeaveAlone,

    /// <summary>
    /// Nothing runs it and a step says it is running: the Orchestrator settles it, failing that step.
    /// </summary>
    Settle
}

/// <summary>
/// Whether a quiet group execution has lost its workflow, decided from what Temporal says of each workflow that may run
/// it (ADR012).
/// </summary>
/// <remarks>
/// Only a group with a step running is asked about, and a step is started by its workflow. So when none of the group's
/// workflows runs, the group has lost the one that started it.
/// </remarks>
internal static class GroupLivenessCheck
{
    public static LivenessVerdict Decide(IReadOnlyCollection<WorkflowState> workflows) =>
        workflows.Any(state => state == WorkflowState.Running) ? LivenessVerdict.LeaveAlone : LivenessVerdict.Settle;
}
