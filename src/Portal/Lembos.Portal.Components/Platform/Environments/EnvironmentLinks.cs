using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Platform.Environments;

/// <summary>
/// The addresses inside one environment's page: which tab is shown, which slot is open, and which workflow is open
/// beside its rows.
/// </summary>
/// <remarks>
/// What is in view lives in the URL (ADR017), so a link somebody pastes into a review opens what they were looking
/// at. The page and each of its tabs write these addresses. One spelling makes sure that a link written by one tab
/// opens correctly in another.
/// </remarks>
public static class EnvironmentLinks
{
    /// <summary>Which slot is open on the Slot allocation tab.</summary>
    public const string SlotParam = "slot";

    /// <summary>
    /// A slot, open on the Slot allocation tab, with its actions and the instances it hosts.
    /// </summary>
    /// <remarks>
    /// Named rather than keyed by the instance's id, because a person knows a slot as "environment × slot", and the
    /// id is only what the platform assigned. A link somebody pastes into a review still works after the slot is torn
    /// down and realised again. A link to the instance does not.
    /// </remarks>
    public static string Slot(Guid environmentId, string slot) =>
        $"{EntityTypes.Environments.HrefFor(environmentId)}?tab={TabKeys.Allocation}&{SlotParam}={Uri.EscapeDataString(slot)}";

    /// <summary>The Activity tab: every workflow of the environment, newest first.</summary>
    public static string Activity(Guid environmentId) =>
        WorkflowLinks.Activity(EntityTypes.Environments.HrefFor(environmentId));

    /// <summary>
    /// The Activity tab with one workflow open: a provision, a preview, a drain, a teardown, or an incoming release.
    /// Its details open the group that it waits on, or the group that failed.
    /// </summary>
    public static string Workflow(Guid environmentId, Guid workflowId) =>
        WorkflowLinks.Workflow(EntityTypes.Environments.HrefFor(environmentId), workflowId);

    /// <summary>
    /// One group of an environment's workflow, in the attempt it ran in, so a level's failure opens where it failed.
    /// </summary>
    public static string Group(Guid environmentId, Guid workflowId, int attempt, string groupKey) =>
        WorkflowLinks.Group(EntityTypes.Environments.HrefFor(environmentId), workflowId, attempt, groupKey);
}
