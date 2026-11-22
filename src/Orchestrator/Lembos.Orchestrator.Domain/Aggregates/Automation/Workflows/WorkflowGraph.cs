namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Moves one attempt's groups along its workflow's graph (ADR012): a group is reached once every group before it has
/// passed, and cancelled, with why, once one of them cannot.
/// </summary>
/// <remarks>
/// It walks the groups in the order they are laid out, which their dependencies allow. A group cancelled here ends at
/// once, so the groups after it are cancelled in the same walk rather than one advance at a time.
/// </remarks>
public static class WorkflowGraph
{
    public static void Advance(Workflow workflow, IReadOnlyCollection<GroupExecution> executions, Guid? byId)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(executions);

        var byKey = executions.ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal);

        foreach (var group in workflow.Groups.OrderBy(group => group.Order))
        {
            // A group ended before it was reached, as one marked inactive, is passed over: nothing reaches or cancels it.
            if (!byKey.TryGetValue(group.Key, out var execution) || execution.IsReached || execution.IsEnded)
                continue;

            var before = group.DependsOn.Select(key => byKey.GetValueOrDefault(key)).ToList();

            // An attempt laid out only in part reaches nothing: a group before it that has no execution never passes.
            if (before.Any(earlier => earlier is null))
                continue;

            if (before.FirstOrDefault(earlier => earlier!.IsEnded && !earlier.HasPassed) is { } blocked)
            {
                var label = workflow.FindGroup(blocked.GroupKey)?.Label ?? blocked.GroupKey;
                execution.Cancel($"Not reached: {label} did not pass.", byId);
                continue;
            }

            if (before.All(earlier => earlier!.HasPassed))
                execution.Reach(byId, group.Holds?.Id);
        }
    }
}
