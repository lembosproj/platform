using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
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
    /// as it is now, while it plans or once it has planned. A preview that failed or was cancelled is asked for again.
    /// </summary>
    public static async ValueTask<DraftVersionPreviewWorkflow?> ReusableAsync(
        IWorkflowReader workflows, Environment environment, EnvironmentVersion draft, CancellationToken ct) =>
        (await workflows.ListForVersionAsync(WorkflowType.DraftVersionPreview, environment.ToRef(), VersionRef(draft), ct))
            .OfType<DraftVersionPreviewWorkflow>()
            .FirstOrDefault(preview => preview.IsCurrentFor(draft.Id, draft.ContentHash)
                                       && preview.LatestAttempt?.Status is AttemptStatus.Running or AttemptStatus.Succeeded);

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
