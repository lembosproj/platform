using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// A draft's previews (ADR012): the newest, whether it still answers for the draft, and whether one is planning.
/// </summary>
internal static class DraftPreviewReader
{
    /// <summary>
    /// The draft's newest preview, whether or not it still answers for the draft. Null where it has none.
    /// </summary>
    public static async ValueTask<DraftVersionPreviewWorkflow?> NewestAsync(
        IWorkflowReader workflows, Environment environment, EnvironmentVersion draft, CancellationToken ct) =>
        (await workflows.ListForVersionAsync(WorkflowType.DraftVersionPreview, environment.ToRef(), VersionRef(draft), ct))
            .OfType<DraftVersionPreviewWorkflow>()
            .FirstOrDefault();

    /// <summary>
    /// The draft's preview that a new ask is answered with, in place of a new preview: the newest preview of the draft
    /// as it is now, while it plans or once it has planned, and planned against what still stands. A preview that
    /// failed, was cancelled or went stale is asked for again.
    /// </summary>
    public static async ValueTask<DraftVersionPreviewWorkflow?> ReusableAsync(
        IWorkflowReader workflows,
        IEnvironmentInstanceReader instances,
        Environment environment,
        EnvironmentVersion draft,
        CancellationToken ct)
    {
        var reusable = (await workflows.ListForVersionAsync(WorkflowType.DraftVersionPreview, environment.ToRef(), VersionRef(draft), ct))
            .OfType<DraftVersionPreviewWorkflow>()
            .FirstOrDefault(preview => preview.IsCurrentFor(draft.Id, draft.ContentHash)
                                       && preview.LatestAttempt?.Status is AttemptStatus.Running or AttemptStatus.Succeeded);

        return reusable is not null && await StalenessAsync(reusable, instances, environment, ct) is null ? reusable : null;
    }

    /// <summary>
    /// Why a preview no longer says what publishing would do: the environment was applied, torn down or rebuilt after
    /// it started to plan, so it planned against a state that is gone. Null while what it planned against still stands.
    /// </summary>
    /// <remarks>
    /// Counted from when its latest attempt started, since a plan reads the state as it is when it runs. Any change
    /// counts, even at a level it did not plan: a teardown of a slot changes what the foundation's plan would find.
    /// </remarks>
    public static async ValueTask<PreviewStaleness?> StalenessAsync(
        DraftVersionPreviewWorkflow preview,
        IEnvironmentInstanceReader instances,
        Environment environment,
        CancellationToken ct)
    {
        if (preview.LatestAttempt is not { } attempt)
            return null;

        var foundation = await instances.GetFoundationAsync(environment.Id, ct);
        var slots = await instances.GetForEnvironmentAsync(environment.Id, ct);

        var changes = slots
            .Select(slot => (Level: $"Slot '{slot.SlotName}'", Change: slot.FirstChangeSince(attempt.CreatedAt)))
            .Prepend((Level: "The foundation", Change: foundation?.FirstChangeSince(attempt.CreatedAt)))
            .Where(level => level.Change is not null)
            .OrderBy(level => level.Change!.At)
            .ToList();

        if (changes.Count == 0)
            return null;

        var (first, change) = (changes[0].Level, changes[0].Change!);

        return new PreviewStaleness(
            change.At,
            $"{first} was {(change.TornDown ? "torn down" : "built")} after this preview started to plan, so it planned "
            + "against what no longer stands. Preview the draft again.");
    }

    /// <summary>
    /// The draft's preview still planning, if any. At most one plans at a time, because the draft is held meanwhile.
    /// </summary>
    public static async ValueTask<DraftVersionPreviewWorkflow?> PlanningAsync(
        IWorkflowReader workflows, Environment environment, EnvironmentVersion draft, CancellationToken ct) =>
        (await workflows.ListRunningAsync(WorkflowType.DraftVersionPreview, environment.ToRef(), ct))
            .OfType<DraftVersionPreviewWorkflow>()
            .FirstOrDefault(preview => preview.DraftVersionRef.Id == draft.Id);

    private static EntityRef VersionRef(EnvironmentVersion draft) =>
        EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, draft.Id);
}

/// <summary>Why a draft's preview no longer says what publishing would do, and since when.</summary>
/// <param name="Since">When what it planned against first changed.</param>
/// <param name="Reason">What changed, in a sentence.</param>
public sealed record PreviewStaleness(DateTimeOffset Since, string Reason);
