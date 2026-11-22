namespace Lembos.WorkflowTriggers;

/// <summary>
/// Stages a trigger on the caller's own unit of work.
/// </summary>
/// <remarks>
/// Deliberately has no save of its own. The whole guarantee is that the trigger and the change that owes it
/// commit together, and a writer that could commit on its own would be a writer that could commit
/// <em>without</em> it.
/// </remarks>
public interface IWorkflowTriggerWriter
{
    /// <summary>Adds <paramref name="trigger"/> to the pending changes; the caller's commit persists it.</summary>
    void Enqueue(WorkflowTrigger trigger);
}
