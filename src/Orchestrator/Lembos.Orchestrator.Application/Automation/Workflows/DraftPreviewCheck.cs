using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Exceptions;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Holds a draft as it is while a preview of it plans (ADR012). A change to the draft, publishing it or discarding it
/// waits until the preview has planned, or is cancelled.
/// </summary>
/// <remarks>
/// A preview that went on planning a draft that changed while it planned would answer for a draft that is gone.
/// Publishing meanwhile would build a version that nobody saw planned. The draft is held only while the preview plans,
/// because a preview is short, and its answer is what the person is waiting to read.
/// </remarks>
internal static class DraftPreviewCheck
{
    /// <param name="act">What the person was doing, as the refusal words it: "changing it", "publishing it".</param>
    public static async ValueTask EnsureNotPlanningAsync(
        IWorkflowReader workflows, Environment environment, EnvironmentVersion draft, string act, CancellationToken ct)
    {
        if (await DraftPreviewReader.PlanningAsync(workflows, environment, draft, ct) is not null)
        {
            throw new OrchestratorDomainException(
                $"A preview of version '{draft.VersionTag}' is still planning. Wait for it to finish, or cancel it, before "
                + $"{act}.");
        }
    }
}
