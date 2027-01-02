using System.Text.Json;
using Lembos.Core.Automation;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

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
        // Neither has a step that changes anything, so neither can find a resource in its way.
        if (workflow is DriftCheckWorkflow or DraftVersionPreviewWorkflow)
            return [];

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

    /// <summary>
    /// The resources that the standing deployment left in place and that its state no longer records, as a drift check
    /// reports them (ADR005). Each has the ID the deployment recorded, which an adoption imports it by.
    /// </summary>
    /// <remarks>
    /// Empty where the two lists cannot be compared: one of them was cut short or is not known, or work after the
    /// deployment started to change what stands, and may have removed the resource on purpose.
    /// </remarks>
    /// <param name="found">What the check's tool read.</param>
    public static async ValueTask<IReadOnlyList<DriftedResource>> LostSinceDeploymentAsync(
        WorkloadInstance? instance, RecordDriftCommand found, IGroupExecutionReader executions, CancellationToken ct)
    {
        if (instance is not { Deployment: { ToolType: not BlueprintToolType.Helm } standing }
            || found is not { Omitted: 0, Unchanged: { } unchanged, UnchangedOmitted: 0 }
            || await executions.GetAsync(standing.MadeBy.Id, ct) is not { } deployed
            || deployed.Steps.Select(step => step.Report).OfType<ReadOutputsReport>().FirstOrDefault()
                is not { Standing: { } left, StandingOmitted: 0 })
        {
            return [];
        }

        var read = found.Drifted.Select(resource => resource.Address)
            .Concat(unchanged.Select(resource => resource.Address))
            .ToHashSet(StringComparer.Ordinal);
        var lost = left.Where(resource => !read.Contains(resource.Address)).ToList();

        if (lost.Count == 0 || (await executions.ListEndedAtAsync(instance.Id, ct)).Any(ChangedSince))
            return [];

        return
        [
            .. lost.Select(resource => new DriftedResource(
                resource.Address, DriftChange.OutsideState, [], Before: resource.Values, Sensitive: resource.Sensitive,
                ExistingId: IdOf(resource.Values)))
        ];

        bool ChangedSince(GroupExecution execution) =>
            execution.Id != deployed.Id
            && execution.Steps.Any(step => step is { Type: WorkflowStepType.Apply or WorkflowStepType.Destroy, StartedAt: { } started }
                                           && started > deployed.EndedAt);
    }

    /// <summary>
    /// The resources that the latest drift check of <paramref name="instance"/> found outside the state, each with the ID
    /// it is adopted by. Leaves out one whose ID is not known. Empty once the deployment it checked no longer stands.
    /// </summary>
    public static async ValueTask<IReadOnlyList<ResourceOutsideState>> FoundByDriftCheckAsync(
        WorkloadInstance instance, IGroupExecutionReader executions, CancellationToken ct) =>
        instance.CurrentDrift is { FoundDrift: true } drift && await executions.GetAsync(drift.MadeBy.Id, ct) is { } check
            ? FoundBy(check)
            : [];

    /// <summary>The same, of a drift check already read.</summary>
    public static IReadOnlyList<ResourceOutsideState> FoundBy(GroupExecution check) =>
    [
        .. check.Steps.Select(step => step.Report).OfType<DriftReport>()
            .SelectMany(report => report.Drifted)
            .Where(resource => resource is { Change: DriftChange.OutsideState, ExistingId: not null })
            .Select(resource => new ResourceOutsideState(
                check.GroupKey, resource.Address, resource.ExistingId!, AdoptionChoice.Adopt))
    ];

    /// <summary>The <c>id</c> attribute a resource was recorded with; null where its values were not kept or hold none.</summary>
    private static string? IdOf(string? values)
    {
        if (values is null)
            return null;

        using var document = JsonDocument.Parse(values);

        return document.RootElement.ValueKind == JsonValueKind.Object
               && document.RootElement.TryGetProperty("id", out var id)
               && id.ValueKind == JsonValueKind.String
               && id.GetString() is { Length: > 0 } value
            ? value
            : null;
    }
}
