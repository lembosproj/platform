using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Application.Organization.Notifications;

/// <summary>
/// What one event does to people's inboxes. It raises a topic on a scope, or it settles a scope that it answers.
/// </summary>
/// <param name="Topic">The topic raised; null when it settles.</param>
/// <param name="Settlement">How a settled scope ended; null when it raises.</param>
/// <param name="OnlyFor">
/// Settles only one person's entry, for example the approver's when more approvals are owed.
/// </param>
public sealed record NotificationCue(
    string Scope,
    NotificationTopic? Topic = null,
    string? Settlement = null,
    Guid? OnlyFor = null)
{
    public static NotificationCue Raise(NotificationTopic topic, string scope) => new(scope, Topic: topic);

    public static NotificationCue Settle(string scope, string settlement, Guid? onlyFor = null) =>
        new(scope, Settlement: settlement, OnlyFor: onlyFor);
}

/// <summary>
/// The audit entries of a subject's notifying events from one commit, in the order the events were raised.
/// </summary>
public sealed record NotifyRequest(IReadOnlyList<Guid> AuditEntryIds);

/// <summary>
/// Which events people are told about, and which events answer what they were told. The whole list is in one place
/// (ADR019).
/// </summary>
/// <remarks>
/// Pure, as <c>WorkflowTriggerMap</c> is. The commit asks it whether an event notifies at all. The delivery asks it
/// again what the event does, from the audit entry that the commit wrote. This map does not decide who is told. That
/// needs the subject and its owners, which only the delivery reads.
/// </remarks>
public static class NotificationMap
{
    // How a scope can end, said once so that how each one went (SeverityOf) is read from the same words.
    private const string Approved = "Approved";
    private const string YouApproved = "You approved";
    private const string Rejected = "Rejected";
    private const string Cancelled = "Cancelled";
    private const string NoLongerAsked = "No longer asked";
    private const string Failed = "Failed";
    private const string Superseded = "Superseded";
    private const string Recovered = "Recovered";
    private const string Left = "Left the slot";
    private const string WentOn = "Went on";
    private const string NoDriftFound = "No drift found";
    private const string DeployedAgain = "Deployed again";

    public static IReadOnlyList<NotificationCue> For(IDomainEvent domainEvent) => domainEvent switch
    {
        // ── A release's destination: people are asked to agree to it going there, and it fails or a newer release takes
        // its place ──
        ApprovalAskedDomainEvent { GroupType: nameof(StepGroupType.Destination) } asked =>
            [NotificationCue.Raise(NotificationTopic.ReleaseApprovalNeeded, GroupApproval(asked.EntityId))],
        GroupExecutionFailedDomainEvent { GroupType: nameof(StepGroupType.Destination) } failed =>
        [
            NotificationCue.Settle(GroupApproval(failed.EntityId), Failed),
            NotificationCue.Raise(NotificationTopic.ReleaseFailed, $"group-execution/{failed.EntityId}/failed")
        ],
        GroupExecutionSupersededDomainEvent superseded =>
            [NotificationCue.Settle(GroupApproval(superseded.EntityId), Superseded)],

        // ── A release's destination waits for something it reads that nothing is building: raised when it starts to, and
        // settled when the destination ends, however it ends ──
        DestinationAwaitsDependencyDomainEvent waits =>
            [NotificationCue.Raise(NotificationTopic.ReleaseAwaitsDependency, DependencyWait(waits.EntityId))],
        GroupExecutionEndedDomainEvent { GroupType: nameof(StepGroupType.Destination) } ended =>
            [NotificationCue.Settle(DependencyWait(ended.EntityId), EndingOf(ended.Status))],

        // ── Instance step groups: a policy step waits for people, and a group fails ── A preview's or a drift check's
        // failure is the answer to the person who asked, on its sheet: it changed nothing to tell others of.
        GroupExecutionFailedDomainEvent { GroupType: nameof(StepGroupType.Preview) or nameof(StepGroupType.DriftCheck) } => [],
        ApprovalAskedDomainEvent asked => [NotificationCue.Raise(NotificationTopic.PlanApprovalNeeded, GroupApproval(asked.EntityId))],
        // A person who agreed for one policy and may still agree for another keeps the request open in their inbox.
        StepApprovalRecordedDomainEvent { StillAsked: true } => [],
        StepApprovalRecordedDomainEvent recorded =>
            [NotificationCue.Settle(GroupApproval(recorded.EntityId), YouApproved, onlyFor: recorded.ApprovedById)],
        // Nobody agreed: the last policy asking stopped gating work, and the request was answered by that.
        StepApprovedDomainEvent { ReleasedBecause: { } because } released =>
            [NotificationCue.Settle(GroupApproval(released.EntityId), Because(NoLongerAsked, Excerpt(because)))],
        StepApprovedDomainEvent approved => [NotificationCue.Settle(GroupApproval(approved.EntityId), Approved)],
        StepRejectedDomainEvent rejected =>
            [NotificationCue.Settle(GroupApproval(rejected.EntityId), Because(Rejected, Excerpt(rejected.Reason)))],
        GroupExecutionCancellationRequestedDomainEvent cancelling =>
            [NotificationCue.Settle(GroupApproval(cancelling.EntityId), Cancelled)],
        GroupExecutionFailedDomainEvent failed =>
        [
            NotificationCue.Settle(GroupApproval(failed.EntityId), Failed),
            NotificationCue.Raise(NotificationTopic.InstanceWorkFailed, $"group-execution/{failed.EntityId}/failed")
        ],

        // ── Checks: a failure raises, a recovery settles, and Unknown — a check asked for again — does neither ──
        ExecutionTargetVerificationChangedDomainEvent target =>
            Check($"execution-target/{target.EntityId}/verification", target.Status, nameof(VerificationStatus.Reachable)),
        CredentialVerificationChangedDomainEvent credential =>
            Check(
                $"credential/{credential.EntityId}/{credential.Purpose}/{credential.Scope ?? "any"}/verification",
                credential.Status, nameof(VerificationStatus.Reachable)),
        BlueprintVersionAvailabilityChangedDomainEvent availability =>
            Check(
                $"blueprint-version/{availability.BlueprintVersionId}/availability",
                availability.NewAvailability, nameof(BlueprintVersionAvailability.Available)),

        // ── Drains: a placement still standing past its drain's deadline raises; leaving the slot settles it ──
        WorkloadInstanceDrainOverdueDomainEvent overdue =>
            [NotificationCue.Raise(NotificationTopic.DrainOverdue, DrainOverdue(overdue.EntityId))],

        // ── Drift: a check that finds drift, or other drift than before, raises; drift put right, or the placement
        // leaving, settles it. The same drift found again raises nothing, so the scope is told of each finding once ──
        WorkloadInstanceDriftDetectedDomainEvent drifted =>
            [NotificationCue.Raise(NotificationTopic.InstanceDrifted, Drifted(drifted.EntityId))],
        WorkloadInstanceDriftResolvedDomainEvent resolved =>
        [
            NotificationCue.Settle(
                Drifted(resolved.EntityId),
                resolved.ResolvedBy == nameof(DriftResolution.Deployment) ? DeployedAgain : NoDriftFound)
        ],
        WorkloadInstanceTerminatedDomainEvent left =>
            [NotificationCue.Settle(DrainOverdue(left.EntityId), Left), NotificationCue.Settle(Drifted(left.EntityId), Left)],

        _ => []
    };

    /// <summary>
    /// How a settled scope went for whoever was told about it. It is <c>Success</c> when the scope ended well:
    /// approved, recovered, left the slot, went on, no drift found or deployed again. It is <c>Error</c> when it was
    /// rejected or failed. It is <c>Normal</c> when it ended without an answer, for example cancelled, superseded or
    /// abandoned. So a channel that shows the ending can show how it went without reading its words.
    /// </summary>
    public static string SeverityOf(string settlement) =>
        settlement is Approved or YouApproved or Recovered or Left or WentOn or NoDriftFound or DeployedAgain ? "Success"
        : settlement == Failed || settlement.StartsWith(Rejected, StringComparison.Ordinal) ? "Error"
        : "Normal";

    /// <summary>
    /// The partition a subject's notifications are delivered in, so they settle in the order they were raised.
    /// </summary>
    public static string PartitionFor(IDomainEvent domainEvent) => $"notify:{domainEvent.EntityType}:{domainEvent.EntityId}";

    /// <summary>
    /// The trigger that delivers a subject's notifying events from one commit. It carries every one of them, in order.
    /// The commit's own deduplication would otherwise keep only one per partition.
    /// </summary>
    public static WorkflowTrigger Trigger(string partitionKey, IReadOnlyList<Guid> auditEntryIds, string? correlationId)
    {
        var request = new NotifyRequest(auditEntryIds);

        return WorkflowTrigger.Create(
            partitionKey: partitionKey,
            workflowType: PlatformWorkflows.Notify,
            workflowIdPrefix: "notify",
            // Handled in this service (NotifyTrigger), so no fleet polls it; the queue is only the row's shape.
            taskQueue: PlatformWorkflows.IdentitySyncQueue,
            argument: request,
            correlationId: correlationId);
    }

    private static string DrainOverdue(Guid placementId) => $"workload-instance/{placementId}/drain-overdue";

    private static string Drifted(Guid placementId) => $"workload-instance/{placementId}/drifted";

    private static string DependencyWait(Guid groupExecutionId) => $"group-execution/{groupExecutionId}/awaits-dependency";

    /// <summary>How a destination's ending is shown to whoever was told that it waited.</summary>
    private static string EndingOf(string status) => status switch
    {
        nameof(StepStatus.Succeeded) => WentOn,
        nameof(StepStatus.Failed) => Failed,
        nameof(StepStatus.Cancelled) => Cancelled,
        nameof(StepStatus.Superseded) => Superseded,
        nameof(StepStatus.Rejected) => Rejected,
        _ => status
    };

    private static string GroupApproval(Guid groupExecutionId) => $"group-execution/{groupExecutionId}/approval";

    private static IReadOnlyList<NotificationCue> Check(string scope, string status, string passing) =>
        status == passing ? [NotificationCue.Settle(scope, Recovered)]
        : status == nameof(VerificationStatus.Unknown) ? []
        : [NotificationCue.Raise(NotificationTopic.CheckFailed, scope)];
}
