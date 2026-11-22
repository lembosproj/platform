using Lembos.Core.Automation;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// What a piece of work plans to change, summed over the plans and diffs its steps reported: how many things it adds,
/// changes and destroys.
/// </summary>
/// <param name="IsComplete">
/// Whether every plan that found changes counted them by type of change. A chart's diff that does not name its objects
/// counts them as changes without saying which it adds or removes, so the sum is not complete.
/// </param>
public sealed record ChangeCounts(int Add, int Change, int Destroy, bool IsComplete)
{
    /// <summary>
    /// The changes planned by <paramref name="steps"/>; null where none of them planned, so "nothing planned yet" never
    /// reads as "no changes".
    /// </summary>
    public static ChangeCounts? Of(IEnumerable<StepExecution> steps)
    {
        ChangeCounts? sum = null;

        foreach (var step in steps)
        {
            var counted = step.Report switch
            {
                PlanReport plan => new ChangeCounts(
                    plan.Add ?? 0, plan.Change ?? 0, plan.Destroy ?? 0,
                    !plan.HasChanges || plan is { Add: not null, Change: not null, Destroy: not null }),
                DiffReport { Changes: { } listed, Omitted: 0 } => Counted(listed),
                DiffReport diff => new ChangeCounts(0, diff.ObjectsChanged ?? 0, 0, !diff.HasChanges),
                _ => null
            };

            if (counted is not null)
                sum = sum is null ? counted : sum + counted;
        }

        return sum;
    }

    /// <summary>A diff's objects counted as Terraform counts its resources: a replacement once on each side.</summary>
    private static ChangeCounts Counted(IReadOnlyList<PlannedChange> listed) => new(
        listed.Count(change => change.Action is ChangeAction.Create or ChangeAction.Replace),
        listed.Count(change => change.Action == ChangeAction.Update),
        listed.Count(change => change.Action is ChangeAction.Delete or ChangeAction.Replace),
        IsComplete: true);

    /// <summary>Whether <paramref name="other"/> plans the same changes, both counted completely.</summary>
    public bool Matches(ChangeCounts? other) =>
        other is not null && IsComplete && other.IsComplete
        && (Add, Change, Destroy) == (other.Add, other.Change, other.Destroy);

    /// <summary>Whether it is complete and plans no change at all.</summary>
    public bool IsNone => IsComplete && Add == 0 && Change == 0 && Destroy == 0;

    public static ChangeCounts operator +(ChangeCounts left, ChangeCounts right) =>
        new(left.Add + right.Add, left.Change + right.Change, left.Destroy + right.Destroy, left.IsComplete && right.IsComplete);
}
