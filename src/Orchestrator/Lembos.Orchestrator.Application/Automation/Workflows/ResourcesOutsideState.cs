using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>A resource an apply found standing outside its tool's state, and what <see cref="Adoption"/> says to do about it.</summary>
/// <param name="GroupKey">The group whose apply found it.</param>
/// <param name="Address">Its address in the root module, as the tool named it.</param>
/// <param name="ExistingId">The ID the tool's error named for what stands there.</param>
internal sealed record ResourceOutsideState(string GroupKey, string Address, string ExistingId, AdoptionChoice Choice)
{
    /// <summary>Why it is neither adopted nor replaced; null when it may be.</summary>
    public string? WhyNot => Choice == AdoptionChoice.Neither ? Adoption.NotOurs(Address) : null;
}

/// <summary>
/// The resources the latest attempt of a workflow found standing outside its tool's state, each with its choice (ADR012).
/// A retry refuses by it, and a run's page suggests by it, so the two cannot disagree.
/// </summary>
internal static class ResourcesOutsideState
{
    /// <param name="ran">The latest attempt's group executions, by group key.</param>
    public static async ValueTask<IReadOnlyList<ResourceOutsideState>> OfAsync(
        InstanceWorkflow workflow,
        IReadOnlyDictionary<string, GroupExecution> ran,
        IGroupExecutionReader executions,
        CancellationToken ct)
    {
        List<ResourceOutsideState> found = [];

        foreach (var group in workflow.InstanceStepGroups)
        {
            if (ran.GetValueOrDefault(group.Key) is not { } failing
                || failing.FindStep(group.ChangingStep)?.Report is not ApplyReport { Changes: { } changes })
            {
                continue;
            }

            var outside = changes.Where(change => change is { Outcome: ChangeOutcome.Failed, ExistingId: not null }).ToList();

            if (outside.Count == 0)
                continue;

            // Every earlier work at the same instance counts, of this workflow or another: a release whose create failed
            // leaves the resource for the next release to find.
            var earlier = failing.InstanceId is { } instanceId
                ? (await executions.ListEndedAtAsync(instanceId, ct)).Where(execution => execution.Id != failing.Id).ToList()
                : [];

            found.AddRange(outside.Select(change => new ResourceOutsideState(
                group.Key, change.Address, change.ExistingId!, Adoption.Choose(change.Address, failing, earlier))));
        }

        return found;
    }
}
