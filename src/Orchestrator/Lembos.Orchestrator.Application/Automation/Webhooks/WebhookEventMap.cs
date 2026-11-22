using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Webhooks;

/// <summary>
/// What one domain event publishes: a catalog type about a subject, and the event's own facts its data needs.
/// </summary>
/// <remarks>
/// The facts that the event carries and the subject does not keep — a reason, how many approvals — travel with the cue.
/// Everything the subject does keep is read when the event is rendered.
/// </remarks>
/// <param name="SubjectType">
/// The entity type the event is about: <c>group-execution</c>, <c>workload-instance</c>, or the checked entity's.
/// </param>
/// <param name="Count">How many approvals were given, or were asked for at a policy step.</param>
/// <param name="Check">
/// For a check: which one — <c>Connection</c>, <c>Availability</c>, or a credential's purpose.
/// </param>
/// <param name="Scope">For a check: which part — a credential's source type, a blueprint's version tag.</param>
/// <param name="Status">
/// For a check: what it found. For resolved drift: what resolved it, <c>Check</c> or <c>Deployment</c>.
/// </param>
/// <param name="CheckId">
/// The group execution of the check that found it: a drift check, or the check of a target, a credential or a blueprint
/// version.
/// </param>
public sealed record WebhookCue(
    string Type,
    string SubjectType,
    Guid SubjectId,
    string? Reason = null,
    int? Count = null,
    string? Check = null,
    string? Scope = null,
    string? Status = null,
    Guid? CheckId = null);

/// <summary>A cue as one commit owes it: the id its event goes out under, and when it happened.</summary>
/// <param name="Id">
/// The event's id. Every webhook it goes to shares this id, and the id keeps the event from being owed twice.
/// </param>
/// <param name="AuditEntryId">
/// The audit entry that the event behind the cue wrote; null for a progress event, which writes none.
/// </param>
public sealed record OwedWebhookEventDto(Guid Id, DateTimeOffset Time, WebhookCue Cue, Guid? AuditEntryId = null);

/// <summary>A subject's publishing events from one commit, in the order they were raised.</summary>
public sealed record PublishWebhookEventsRequest(IReadOnlyList<OwedWebhookEventDto> Events);

/// <summary>
/// Which domain events the platform's webhooks are told of, and as which catalog type — the whole list (ADR020).
/// </summary>
/// <remarks>
/// Pure, as <c>WorkflowTriggerMap</c> and <c>NotificationMap</c> are. The commit asks it about every event it raises,
/// progress events included: a workflow group that starts writes no audit entry and is still published. This map does
/// not decide which webhooks are told. That needs the subject's owner and the groups above it. For a narrowed webhook,
/// it also needs a workflow group's environment and subject, or a release's items, and only the publishing reads those
/// (ADR020). A promotion's environment is the event's own fact, not the release's, so it travels on the cue.
/// </remarks>
public static class WebhookEventMap
{
    public static IReadOnlyList<WebhookCue> For(IDomainEvent domainEvent) => domainEvent switch
    {
        // ── Workflow groups: a group that works on an instance, and a release going into an environment for its approval ──
        // A preview and a drift check change nothing; told that a preview's group succeeded, a receiver would read that
        // what it planned is in place, and a drift check's success says nothing about whether it found drift.
        GroupExecutionReachedDomainEvent { GroupType: nameof(StepGroupType.Preview) or nameof(StepGroupType.DriftCheck) } => [],
        GroupExecutionEndedDomainEvent { GroupType: nameof(StepGroupType.Preview) or nameof(StepGroupType.DriftCheck) } => [],
        GroupExecutionFailedDomainEvent { GroupType: nameof(StepGroupType.Preview) or nameof(StepGroupType.DriftCheck) } => [],
        GroupExecutionReachedDomainEvent { InstanceId: not null } reached => [Group(WebhookEventTypes.GroupStarted, reached.EntityId)],
        ApprovalAskedDomainEvent asked =>
            [Group(WebhookEventTypes.GroupAwaitingApproval, asked.EntityId) with { Count = asked.ApprovalsAsked }],
        StepApprovedDomainEvent approved => [Group(WebhookEventTypes.GroupApproved, approved.EntityId) with { Count = approved.Approvals }],
        StepRejectedDomainEvent rejected => [Group(WebhookEventTypes.GroupRejected, rejected.EntityId) with { Reason = rejected.Reason }],
        GroupExecutionEndedDomainEvent { InstanceId: not null, Status: nameof(StepStatus.Succeeded) } succeeded =>
            [Group(WebhookEventTypes.GroupSucceeded, succeeded.EntityId)],
        GroupExecutionEndedDomainEvent { InstanceId: not null, Status: nameof(StepStatus.Cancelled) } cancelled =>
            [Group(WebhookEventTypes.GroupCancelled, cancelled.EntityId)],
        GroupExecutionFailedDomainEvent failed => [Group(WebhookEventTypes.GroupFailed, failed.EntityId) with { Reason = failed.Error }],

        // ── Instances: drift found at a placement — once for each finding, as the instance raises it — and put right ──
        WorkloadInstanceDriftDetectedDomainEvent drifted =>
        [
            new WebhookCue(
                WebhookEventTypes.InstanceDrifted, DeliveryEntityTypes.WorkloadInstance, drifted.EntityId, Count: drifted.Count,
                CheckId: drifted.CheckId)
        ],
        WorkloadInstanceDriftResolvedDomainEvent resolved =>
        [
            new WebhookCue(
                WebhookEventTypes.InstanceDriftResolved, DeliveryEntityTypes.WorkloadInstance, resolved.EntityId,
                Status: resolved.ResolvedBy)
        ],

        // ── Checks: a failure publishes, a pass may be a recovery, and Unknown — a check asked for again — is neither ──
        ExecutionTargetVerificationChangedDomainEvent target =>
            Check(InfrastructureEntityTypes.ExecutionTarget, target.EntityId, "Connection", null, target.Status,
                nameof(VerificationStatus.Reachable), target.Message, target.CheckId),
        CredentialVerificationChangedDomainEvent credential =>
            Check(InfrastructureEntityTypes.Credential, credential.EntityId, credential.Purpose, credential.Scope,
                credential.Status, nameof(VerificationStatus.Reachable), credential.Message, credential.CheckId),
        BlueprintVersionAvailabilityChangedDomainEvent availability =>
            Check(InfrastructureEntityTypes.Blueprint, availability.EntityId, "Availability", availability.VersionTag,
                availability.NewAvailability, nameof(BlueprintVersionAvailability.Available), availability.Message,
                availability.CheckId),

        _ => []
    };

    /// <summary>
    /// The partition a subject's events are published in, so they are owed — and sent — in the order they happened.
    /// </summary>
    public static string PartitionFor(IDomainEvent domainEvent) => $"webhooks:{domainEvent.EntityType}:{domainEvent.EntityId}";

    /// <summary>
    /// The trigger that publishes a subject's events from one commit. One trigger carries all of them, in order,
    /// because the commit's own deduplication keeps one trigger per partition.
    /// </summary>
    public static WorkflowTrigger Trigger(string partitionKey, IReadOnlyList<OwedWebhookEventDto> events, string? correlationId)
    {
        var request = new PublishWebhookEventsRequest(events);

        return WorkflowTrigger.Create(
            partitionKey: partitionKey,
            workflowType: PlatformWorkflows.PublishWebhookEvents,
            workflowIdPrefix: "publish-webhook-events",
            // Handled in this service (PublishWebhookEventsTrigger), so no fleet polls it; the queue is only the row's shape.
            taskQueue: PlatformWorkflows.IdentitySyncQueue,
            argument: request,
            correlationId: correlationId);
    }


    private static WebhookCue Group(string type, Guid groupExecutionId) => new(type, AutomationEntityTypes.GroupExecution, groupExecutionId);

    private static IReadOnlyList<WebhookCue> Check(
        string subjectType,
        Guid subjectId,
        string check,
        string? scope,
        string status,
        string passing,
        string? message,
        Guid? checkId) =>
        status == passing
            ? [new WebhookCue(
                WebhookEventTypes.CheckRecovered, subjectType, subjectId, Check: check, Scope: scope, Status: status, CheckId: checkId)]
            : status is nameof(VerificationStatus.Unknown)
                ? []
                : [new WebhookCue(
                    WebhookEventTypes.CheckFailed, subjectType, subjectId, Reason: message, Check: check, Scope: scope,
                    Status: status, CheckId: checkId)];
}
