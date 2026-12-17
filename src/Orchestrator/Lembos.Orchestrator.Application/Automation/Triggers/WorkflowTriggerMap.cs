using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Triggers;

/// <summary>Which domain events require a workflow, and which workflow.</summary>
/// <remarks>
/// This is the only place that answers "what starts work". Read from top to bottom, the <c>switch</c> is the whole
/// list. An event not named here has no effect beyond its audit entry. A reader sees that here, rather than working it
/// out from which handlers happen to be registered.
/// <para>
/// <b>A function, and deliberately not a handler.</b> A handler is a place where any code can run on an event. The
/// first handler to call a second aggregate, send a mail or await an HTTP client would turn the in-process mediator
/// into an integration bus that nobody decided to adopt (ADR008). A method whose only return type is a
/// <see cref="WorkflowTrigger"/> cannot grow into one, because it cannot do anything else.
/// </para>
/// <para>
/// <b>Mode-blind.</b> Nothing here reads <c>UserManagement:Mode</c>. When a directory owns a field, the workflow
/// decides what it may write. If both this map and the workflow decided it, the two places could come to disagree about
/// who owns a name.
/// </para>
/// </remarks>
public static class WorkflowTriggerMap
{
    /// <summary>The trigger that <paramref name="domainEvent"/> requires, or null when it requires none.</summary>
    /// <param name="correlationId">
    /// The trace that caused the work. It is stored so that the later start of the workflow joins that trace.
    /// </param>
    public static WorkflowTrigger? For(IDomainEvent domainEvent, string? correlationId) => domainEvent switch
    {
        // An invitation is the one case that provisions rather than reconciles: there is no account yet, so
        // the workflow creates one and sends the invitation. Registered and self-registered users reach
        // Active without passing through here — their account already exists, which is where their id came
        // from.
        // A notification owed somewhere beyond the inbox, and the code that proves a destination answers: each sent
        // by the Worker, one destination at a time, so a slow relay holds up nobody else's (ADR019).
        NotificationDeliveryOwedDomainEvent owed => Trigger(
            partitionKey: $"notification-destination:{owed.DestinationId}",
            workflowType: PlatformWorkflows.DeliverNotification,
            workflowIdPrefix: "deliver-notification",
            argument: new DeliverNotificationRequest(owed.EntityId),
            taskQueue: PlatformWorkflows.NotificationsQueue,
            correlationId: correlationId),
        // Ordered behind the post it edits by the destination's partition, so the edit never overtakes the post.
        NotificationDeliverySettledDomainEvent settled => Trigger(
            partitionKey: $"notification-destination:{settled.DestinationId}",
            workflowType: PlatformWorkflows.SettleNotificationDelivery,
            workflowIdPrefix: "settle-notification-delivery",
            argument: new SettleNotificationDeliveryRequest(settled.EntityId),
            taskQueue: PlatformWorkflows.NotificationsQueue,
            correlationId: correlationId),
        // Behind the post it edits too: a code's post is recorded by the workflow that sent it, on the same partition.
        NotificationDestinationCodePostSettledDomainEvent code => Trigger(
            partitionKey: $"notification-destination:{code.EntityId}",
            workflowType: PlatformWorkflows.SettleNotificationDestinationCode,
            workflowIdPrefix: "settle-notification-destination-code",
            argument: new SettleNotificationDestinationCodeRequest(
                code.EntityId, code.OwnerType, code.Channel, code.PostedIn, code.PostedAs, code.Connected),
            taskQueue: PlatformWorkflows.NotificationsQueue,
            correlationId: correlationId),
        NotificationDestinationConnectRequestedDomainEvent connecting => Trigger(
            partitionKey: $"notification-destination:{connecting.EntityId}",
            workflowType: PlatformWorkflows.ConnectNotificationDestination,
            workflowIdPrefix: "connect-notification-destination",
            argument: new ConnectNotificationDestinationRequest(connecting.EntityId),
            taskQueue: PlatformWorkflows.NotificationsQueue,
            correlationId: correlationId),

        // An event owed to a group's webhook, and the test that connects one: each sent by the Notifier, one webhook at a
        // time and in order, so a slow endpoint holds up nobody else's and a test never overtakes what came before it
        // (ADR020).
        WebhookDeliveryOwedDomainEvent owedEvent => Trigger(
            partitionKey: $"webhook:{owedEvent.WebhookId}",
            workflowType: PlatformWorkflows.DeliverWebhook,
            workflowIdPrefix: "deliver-webhook",
            argument: new DeliverWebhookRequest(owedEvent.EntityId),
            taskQueue: PlatformWorkflows.NotificationsQueue,
            correlationId: correlationId),
        WebhookVerificationRequestedDomainEvent verifying => Trigger(
            partitionKey: $"webhook:{verifying.EntityId}",
            workflowType: PlatformWorkflows.VerifyWebhook,
            workflowIdPrefix: "verify-webhook",
            argument: new VerifyWebhookRequest(verifying.EntityId),
            taskQueue: PlatformWorkflows.NotificationsQueue,
            correlationId: correlationId),

        UserCreatedDomainEvent created => SyncUser(
            created.UserId, PlatformWorkflows.UserProvisioning, "user-provisioning", correlationId),

        // Everything else about a person converges on one workflow, because they all mean the same thing:
        // Identity's copy of this person is behind. Separate workflows per field would race each other over
        // the same account and would each have to be idempotent against the others.
        UserInvitationResentDomainEvent resent => SyncUser(
            resent.UserId, PlatformWorkflows.UserProvisioning, "user-provisioning", correlationId),
        UserNameChangedDomainEvent renamed => SyncUser(renamed.UserId, correlationId),
        UserEmailChangedDomainEvent readdressed => SyncUser(readdressed.UserId, correlationId),
        UserRoleAssignedDomainEvent assigned => SyncUser(assigned.UserId, correlationId),
        UserRoleRemovedDomainEvent removed => SyncUser(removed.UserId, correlationId),
        UserActivatedDomainEvent activated => SyncUser(activated.UserId, correlationId),
        UserArchivedDomainEvent archived => SyncUser(archived.UserId, correlationId),
        UserRestoredDomainEvent restored => SyncUser(restored.UserId, correlationId),

        // Group membership decides which claims a person carries, so it is that person's sync rather than
        // the group's — the group itself has no account.
        GroupMemberAddedDomainEvent added => SyncUser(added.MemberId, correlationId),
        GroupMemberRemovedDomainEvent left => SyncUser(left.MemberId, correlationId),

        // A role's whole life reaches Identity, not only its permissions. Identity stores the role under the
        // same id, holds its name — membership there is by name — and grants its permissions to every holder,
        // so creating one, renaming it, re-scoping it and withdrawing it all leave the two disagreeing until
        // it is told. Whose tokens are affected is resolved by the workflow and not captured here: membership
        // can change between the commit and the dispatch, and a list fixed now would sync whoever held the
        // role then.
        // A team's machine converges on one workflow the way a person does, and for the same reason: every
        // one of these means Identity's copy of it is behind. Creation and key changes are what carry the key
        // set across; the rest carry roles and status. Reach is deliberately absent — Identity never holds it.
        ServiceAccountCreatedDomainEvent createdMachine => SyncServiceAccount(createdMachine.ServiceAccountId, correlationId),
        ServiceAccountKeyAddedDomainEvent keyAdded => SyncServiceAccount(keyAdded.ServiceAccountId, correlationId),
        ServiceAccountKeyRemovedDomainEvent keyRemoved => SyncServiceAccount(keyRemoved.ServiceAccountId, correlationId),
        ServiceAccountRoleAssignedDomainEvent machineRole => SyncServiceAccount(machineRole.ServiceAccountId, correlationId),
        ServiceAccountRoleRemovedDomainEvent machineRoleGone => SyncServiceAccount(machineRoleGone.ServiceAccountId, correlationId),
        ServiceAccountArchivedDomainEvent archivedMachine => SyncServiceAccount(archivedMachine.ServiceAccountId, correlationId),
        ServiceAccountRestoredDomainEvent restoredMachine => SyncServiceAccount(restoredMachine.ServiceAccountId, correlationId),

        RoleCreatedDomainEvent created => SyncRole(created.RoleId, created.IsBuiltIn, correlationId),
        RoleRenamedDomainEvent renamedRole => SyncRole(renamedRole.RoleId, correlationId: correlationId),
        RolePermissionsChangedDomainEvent permissions => SyncRole(permissions.RoleId, correlationId: correlationId),
        RoleArchivedDomainEvent archivedRole => SyncRole(archivedRole.RoleId, correlationId: correlationId),
        RoleRestoredDomainEvent restoredRole => SyncRole(restoredRole.RoleId, correlationId: correlationId),

        // Publishing is what makes an environment, or a resource, mean something new. An environment's version goes only
        // into its own environment, so it is built there by a provision, which waits for its turn (ADR012). A resource's
        // goes along its path, so it is released: held by the queue, policy, freezes and every plan's review (ADR015).
        // Partitioned by the subject, so two publishes in quick succession are taken in order.
        EnvironmentVersionPublishedDomainEvent published => Trigger(
            partitionKey: $"environment-{published.EntityId}",
            workflowType: PlatformWorkflows.ProvisionEnvironmentVersion,
            workflowIdPrefix: "provision-environment-version",
            argument: new ProvisionEnvironmentVersionRequest(published.EntityId, published.VersionId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId),
        InstanceSpecVersionPublishedDomainEvent { Type: nameof(InstanceSpecType.Resource) } resource => Trigger(
            partitionKey: $"resource-{resource.SubjectId}",
            workflowType: PlatformWorkflows.ResourceRelease,
            workflowIdPrefix: "resource-release",
            argument: new ResourceReleaseRequest(resource.SubjectId, resource.InstanceSpecVersionId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId),

        // A slot converging may let a release go on that waits for a slot there to stand (ADR015).
        EnvironmentInstanceUpToDateDomainEvent converged => EnvironmentReleases(converged.EnvironmentId, correlationId),

        // A placement gone from a slot: where a drain holds the slot, the Orchestrator looks and passes the drain once
        // nothing stands there (ADR005). Partitioned with the environment's other work, so a slot is never let go between
        // a placement leaving and another being recorded.
        WorkloadInstanceTerminatedDomainEvent left => Trigger(
            partitionKey: $"environment-{left.EnvironmentId}",
            workflowType: PlatformWorkflows.SlotEmptied,
            workflowIdPrefix: "slot-emptied",
            argument: new SlotEmptiedRequest(left.EnvironmentId, left.SlotName),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId),

        // A drain's deadline: once it passes, the owners of what still stands there are told. Moved, the deadline sends
        // its own, and this one finds nothing to say. Due later, it has a partition of its own (DelayedPartition).
        EnvironmentInstanceSlotStateChangedDomainEvent { State: nameof(SlotStatus.Draining), DrainingUntil: { } deadline } drained =>
            Trigger(
                partitionKey: DelayedPartition("drain-overdue", drained.EntityId, deadline),
                workflowType: PlatformWorkflows.DrainOverdue,
                workflowIdPrefix: "drain-overdue",
                argument: new DrainOverdueRequest(drained.EntityId, deadline),
                taskQueue: PlatformWorkflows.ExecutionQueue,
                correlationId: correlationId,
                notBefore: deadline),

        // A lifted freeze may let any release along a path on, so the destinations of all of them are looked at —
        // partitioned by the environment, so freezing and lifting it again in quick succession look in order.
        EnvironmentReleasesUnfrozenDomainEvent unfrozen => EnvironmentReleases(unfrozen.EntityId, correlationId),

        // Resuming a subject's releases lets each of them go on from where it stopped; partitioned by its spec, so
        // suspending and resuming again in quick succession look in order.
        InstanceSpecReleasesResumedDomainEvent resumed => EveryRelease($"spec-releases-{resumed.EntityId}", correlationId),

        // ── Connection checks ──
        //
        // Each subject asks for its own check whenever something that could change the answer changes, so the
        // map has one arm per subject rather than one per reason. The ask makes the check here, partitioned by
        // subject so two asks of one target are decided in order; a check's ending looks again, for an ask made
        // while it ran.
        ExecutionTargetCheckRequestedDomainEvent target => StartCheck(
            ConnectionCheckSubject.ExecutionTarget, target.EntityId, correlationId),
        BlueprintVersionCheckRequestedDomainEvent version => StartCheck(
            ConnectionCheckSubject.BlueprintVersion, version.VersionId, correlationId),
        CredentialCheckRequestedDomainEvent credential => StartCheck(
            ConnectionCheckSubject.Credential, credential.EntityId, correlationId),
        WorkflowAttemptEndedDomainEvent { Type: nameof(WorkflowType.CheckConnection) } endedCheck
            when CheckSubjectOf(endedCheck.SubjectType) is { } subject => StartCheck(subject, endedCheck.SubjectId, correlationId),

        // ── Inspects ──
        //
        // A draft level's reading is asked for by a check that found its artifact, and by an import; either makes the
        // inspect here, partitioned by the level's source interface, and an inspect's ending looks again.
        SourceInterfaceReadRequestedDomainEvent read => StartInspect(read.EntityId, correlationId),
        SourceInterfaceImportRequestedDomainEvent import => StartInspect(import.EntityId, correlationId),
        WorkflowAttemptEndedDomainEvent { Type: nameof(WorkflowType.InspectModule) or nameof(WorkflowType.InspectChart) } endedInspect =>
            StartInspect(endedInspect.SubjectId, correlationId),

        // ── Documentation ──
        //
        // A read is asked for when a source is set and on request, and a read's end asks again where an ask came in
        // while it ran. The ask starts the read here, one at a time per documentation; the read itself runs on the
        // Worker, under an id of the read, so a redelivered start finds the one already running.
        DocumentationReadRequestedDomainEvent asked => Trigger(
            partitionKey: $"documentation-{asked.EntityId}",
            workflowType: PlatformWorkflows.StartDocumentationRead,
            workflowIdPrefix: "start-documentation-read",
            argument: new StartDocumentationReadRequest(asked.EntityId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId),
        DocumentationReadStartedDomainEvent started => Trigger(
            partitionKey: $"documentation-{started.EntityId}",
            workflowType: PlatformWorkflows.ReadDocumentation,
            workflowIdPrefix: "read-documentation",
            argument: new ReadDocumentationRequest(started.EntityId, started.ReadId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            workflowId: PlatformWorkflows.ReadDocumentationWorkflowId(started.ReadId),
            correlationId: correlationId),

        // ── An environment's provisions ──
        //
        // A published version's provision waits for its turn from the moment its gate is reached. Work on the environment
        // ending — a provision, a plan, a drain, a teardown — may let it go, and lets a release waiting for the
        // environment to be built go on. Partitioned by the environment, so its queue is decided one look at a time.
        GroupExecutionReachedDomainEvent
        {
            GroupType: nameof(StepGroupType.Gate),
            WorkflowType: nameof(WorkflowType.Provision),
            SubjectType: DeliveryEntityTypes.Environment
        } queued => ProvisionQueue(queued.SubjectId, correlationId),
        WorkflowAttemptEndedDomainEvent { SubjectType: DeliveryEntityTypes.Environment } endedThere =>
            ProvisionQueue(endedThere.SubjectId, correlationId),

        // ── A component's and a resource's releases ──
        //
        // A release's destination is looked at when it is reached, when the people it asks for have agreed, and when work
        // on its subject ends — another release of it, an apply, a rollback, a teardown — which may free its queue or a
        // placement. Partitioned by the subject, so its releases' queue is decided one look at a time (ADR015).
        GroupExecutionReachedDomainEvent { GroupType: nameof(StepGroupType.Destination) } entering =>
            ReleaseDestinations(entering.SubjectType, entering.SubjectId, correlationId),
        StepApprovedDomainEvent { GroupType: nameof(StepGroupType.Destination) } agreedThere =>
            ReleaseDestinations(agreedThere.SubjectType, agreedThere.SubjectId, correlationId),
        WorkflowAttemptEndedDomainEvent { SubjectType: CatalogEntityTypes.Resource or CatalogEntityTypes.Component } endedForSubject =>
            ReleaseDestinations(endedForSubject.SubjectType, endedForSubject.SubjectId, correlationId),

        // ── Workflows ──
        //
        // An attempt is run where its type runs, under an id of its workflow and number, so a redelivered start
        // finds the one already running. What follows a group is decided here, one decision at a time per workflow.
        WorkflowAttemptStartedDomainEvent { Type: nameof(WorkflowType.CheckConnection) } started => Trigger(
            partitionKey: WorkflowPartition(started.WorkflowId),
            workflowType: PlatformWorkflows.CheckConnection,
            workflowIdPrefix: "check-connection",
            argument: new CheckConnectionRequest(started.WorkflowId, started.Attempt),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            workflowId: PlatformWorkflows.CheckConnectionWorkflowId(started.WorkflowId, started.Attempt),
            correlationId: correlationId),
        WorkflowAttemptStartedDomainEvent { Type: nameof(WorkflowType.InspectModule) or nameof(WorkflowType.InspectChart) } startedInspect =>
            Trigger(
                partitionKey: WorkflowPartition(startedInspect.WorkflowId),
                workflowType: PlatformWorkflows.Inspect,
                workflowIdPrefix: "inspect",
                argument: new InspectRequest(startedInspect.WorkflowId, startedInspect.Attempt),
                taskQueue: PlatformWorkflows.ExecutionQueue,
                workflowId: PlatformWorkflows.InspectWorkflowId(startedInspect.WorkflowId, startedInspect.Attempt),
                correlationId: correlationId),
        // An instance step group's plan half starts when the group is reached; a gate only queues and promotes, which is
        // the Orchestrator's, so it runs nothing here. The id names the workflow, attempt and group, and the group holds its instance from here
        // to its end (ADR012).
        // A teardown group with a grace waits it out first: its grace is passed here once its time has come, and passing
        // it, or a person skipping it, starts the plan half (below).
        GroupExecutionReachedDomainEvent { InstanceId: not null, NotBefore: { } notBefore } waiting => Trigger(
            partitionKey: DelayedPartition("pass-grace", waiting.GroupExecutionId, notBefore),
            workflowType: PlatformWorkflows.PassGrace,
            workflowIdPrefix: "pass-grace",
            argument: new PassGraceRequest(waiting.GroupExecutionId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId,
            notBefore: notBefore),
        // A drain looks at its slot as it is reached: the slot may be empty already. Each placement that leaves looks again.
        GroupExecutionReachedDomainEvent { GroupType: nameof(StepGroupType.Drain) } drained => Trigger(
            partitionKey: WorkflowPartition(drained.WorkflowId),
            workflowType: PlatformWorkflows.PassEmpty,
            workflowIdPrefix: "pass-empty",
            argument: new PassEmptyRequest(drained.GroupExecutionId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId),
        GroupExecutionReachedDomainEvent { InstanceId: not null } reached => Trigger(
            partitionKey: WorkflowPartition(reached.WorkflowId),
            workflowType: PlatformWorkflows.InstanceStepGroupPlan,
            workflowIdPrefix: "instance-plan",
            argument: new InstanceStepGroupRequest(reached.WorkflowId, reached.Attempt, reached.GroupExecutionId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            workflowId: PlatformWorkflows.InstanceStepGroupPlanWorkflowId(reached.WorkflowId, reached.Attempt, reached.GroupKey),
            correlationId: correlationId),
        // A destination's steps are the Orchestrator's to pass; none starts work on the worker.
        StepExecutionChangedDomainEvent { GroupType: nameof(StepGroupType.Destination) } => null,
        StepExecutionChangedDomainEvent
        {
            WorkflowType: nameof(WorkflowType.Teardown),
            StepType: nameof(WorkflowStepType.AwaitGrace),
            Status: nameof(StepStatus.Succeeded) or nameof(StepStatus.Skipped)
        } graced => Trigger(
            partitionKey: WorkflowPartition(graced.WorkflowId),
            workflowType: PlatformWorkflows.InstanceStepGroupPlan,
            workflowIdPrefix: "instance-plan",
            argument: new InstanceStepGroupRequest(graced.WorkflowId, graced.Attempt, graced.GroupExecutionId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            workflowId: PlatformWorkflows.InstanceStepGroupPlanWorkflowId(graced.WorkflowId, graced.Attempt, graced.GroupKey),
            correlationId: correlationId),
        // The apply half starts once a reached group's policy step passes: agreed to, asking nobody, or passed as there was
        // nothing to change. Nothing is held open while a person decides. A group passed over whole before it was reached,
        // every step marked inactive, starts nothing.
        StepExecutionChangedDomainEvent
        {
            WorkflowType: nameof(WorkflowType.Provision) or nameof(WorkflowType.Release) or nameof(WorkflowType.Teardown)
                or nameof(WorkflowType.Drain),
            GroupType: nameof(StepGroupType.Provision) or nameof(StepGroupType.Release) or nameof(StepGroupType.Teardown),
            StepType: nameof(WorkflowStepType.EvaluatePolicy),
            Status: nameof(StepStatus.Succeeded) or nameof(StepStatus.Inactive) or nameof(StepStatus.Skipped),
            Reached: true
        } passed => Trigger(
            partitionKey: WorkflowPartition(passed.WorkflowId),
            workflowType: PlatformWorkflows.InstanceStepGroupApply,
            workflowIdPrefix: "instance-apply",
            argument: new InstanceStepGroupRequest(passed.WorkflowId, passed.Attempt, passed.GroupExecutionId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            workflowId: PlatformWorkflows.InstanceStepGroupApplyWorkflowId(passed.WorkflowId, passed.Attempt, passed.GroupKey),
            correlationId: correlationId),
        // A cancel while a step ran asks the worker to stop it. Written after the starts in the same partition, so it is
        // never sent ahead of the half it has come to stop.
        GroupExecutionCancellationRequestedDomainEvent
        {
            WorkflowType: nameof(WorkflowType.Provision) or nameof(WorkflowType.Release) or nameof(WorkflowType.Teardown)
                or nameof(WorkflowType.Drain) or nameof(WorkflowType.DraftVersionPreview) or nameof(WorkflowType.DriftCheck),
            AtRest: false
        } cancelled =>
            Trigger(
                partitionKey: WorkflowPartition(cancelled.WorkflowId),
                workflowType: PlatformWorkflows.InstanceStepGroupCancel,
                workflowIdPrefix: "instance-cancel",
                argument: new InstanceStepGroupRequest(cancelled.WorkflowId, cancelled.Attempt, cancelled.GroupExecutionId),
                taskQueue: PlatformWorkflows.ExecutionQueue,
                workflowId: PlatformWorkflows.InstanceStepGroupCancelWorkflowId(cancelled.WorkflowId, cancelled.Attempt, cancelled.GroupKey),
                correlationId: correlationId),
        GroupExecutionEndedDomainEvent ended => Trigger(
            partitionKey: WorkflowPartition(ended.WorkflowId),
            workflowType: PlatformWorkflows.WorkflowProgress,
            workflowIdPrefix: "workflow-progress",
            // A release ending a group may free its destination, or a placement, for another release of its subject.
            argument: ended is
            {
                WorkflowType: nameof(WorkflowType.Release),
                SubjectType: CatalogEntityTypes.Resource or CatalogEntityTypes.Component
            }
                ? new WorkflowProgressRequest(ended.WorkflowId, ended.Attempt, ended.SubjectType, ended.SubjectId)
                : new WorkflowProgressRequest(ended.WorkflowId, ended.Attempt),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId),

        _ => null
    };

    private static WorkflowTrigger StartCheck(ConnectionCheckSubject subject, Guid subjectId, string? correlationId) =>
        Trigger(
            partitionKey: $"check-{subjectId}",
            workflowType: PlatformWorkflows.StartConnectionCheck,
            workflowIdPrefix: "start-connection-check",
            argument: new StartConnectionCheckRequest(subject, subjectId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId);

    private static WorkflowTrigger StartInspect(Guid sourceInterfaceId, string? correlationId) =>
        Trigger(
            partitionKey: $"inspect-{sourceInterfaceId}",
            workflowType: PlatformWorkflows.StartInspect,
            workflowIdPrefix: "start-inspect",
            argument: new StartInspectRequest(sourceInterfaceId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId);

    private static ConnectionCheckSubject? CheckSubjectOf(string subjectType) => subjectType switch
    {
        InfrastructureEntityTypes.ExecutionTarget => ConnectionCheckSubject.ExecutionTarget,
        InfrastructureEntityTypes.BlueprintVersion => ConnectionCheckSubject.BlueprintVersion,
        InfrastructureEntityTypes.Credential => ConnectionCheckSubject.Credential,
        _ => null
    };

    private static string WorkflowPartition(Guid workflowId) => $"workflow-{workflowId}";

    private static WorkflowTrigger ReleaseDestinations(string subjectType, Guid subjectId, string? correlationId) =>
        Trigger(
            partitionKey: $"release-destinations-{subjectId}",
            workflowType: PlatformWorkflows.ReleaseDestinations,
            workflowIdPrefix: "release-destinations",
            argument: new ReleaseDestinationsRequest(subjectType, subjectId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId);

    private static WorkflowTrigger ProvisionQueue(Guid environmentId, string? correlationId) =>
        Trigger(
            partitionKey: $"provision-queue-{environmentId}",
            workflowType: PlatformWorkflows.ProvisionQueue,
            workflowIdPrefix: "provision-queue",
            argument: new ProvisionQueueRequest(environmentId),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId);

    /// <summary>
    /// The partition of a trigger that is due later than it is written. The trigger gets a partition of its own, named
    /// by what it is for and when it is due.
    /// </summary>
    /// <remarks>
    /// A partition's rows are taken oldest first, and a row is not taken before its time. A trigger due in a week, in a
    /// partition other triggers share, would hold every later one back for that week: a cancelled workflow would not
    /// end, and an environment would not release. Nothing these triggers do has to wait for, or be waited for by,
    /// another trigger.
    /// </remarks>
    private static string DelayedPartition(string purpose, Guid id, DateTimeOffset dueAt) =>
        $"{purpose}-{id}-{dueAt.ToUnixTimeMilliseconds()}";

    private static WorkflowTrigger EnvironmentReleases(Guid environmentId, string? correlationId) =>
        EveryRelease($"environment-releases-{environmentId}", correlationId);

    /// <summary>Looks at the destinations of every release along a path, in the partition of what freed them.</summary>
    private static WorkflowTrigger EveryRelease(string partitionKey, string? correlationId) =>
        Trigger(
            partitionKey: partitionKey,
            workflowType: PlatformWorkflows.ReleaseDestinations,
            workflowIdPrefix: "release-destinations",
            argument: new ReleaseDestinationsRequest(null, null),
            taskQueue: PlatformWorkflows.ExecutionQueue,
            correlationId: correlationId);

    /// <summary>A role's sync, unless it is one of the platform's own.</summary>
    /// <remarks>
    /// Built-in roles are skipped. Skipping them here rather than downstream keeps the table clean. They are seeded on
    /// every startup, which raises their created and permissions-changed events again, and Identity refuses to change
    /// their scope. So each start would leave five rows that could never succeed and could never be dropped. Those rows
    /// would permanently spoil the oldest-pending-age gauge, which is where a stuck trigger is supposed to show up.
    /// <para>
    /// This is not an exception to being mode-blind. The roles the platform ships with are a property of the platform.
    /// They are fixed in <c>BuiltInRoles</c> and are the same in every deployment, not something an installation
    /// configures.
    /// </para>
    /// </remarks>
    private static WorkflowTrigger? SyncRole(Guid roleId, bool? isBuiltIn = null, string? correlationId = null)
    {
        if (isBuiltIn ?? BuiltInRoles.All.Any(role => role.Id == roleId))
            return null;

        return Trigger(
            partitionKey: $"role-{roleId}",
            workflowType: PlatformWorkflows.RolePermissionsSync,
            workflowIdPrefix: "role-sync",
            argument: new RolePermissionsSyncRequest(roleId),
            correlationId: correlationId);
    }

    private static WorkflowTrigger? SyncUser(Guid userId, string? correlationId) =>
        SyncUser(userId, PlatformWorkflows.UserIdentitySync, "user-identity-sync", correlationId);

    /// <summary>A person's sync, unless they are one of the platform's own seeded principals.</summary>
    /// <remarks>
    /// The bootstrap administrator, the platform's own principal and the built-in service accounts exist on
    /// <em>both</em> sides already, seeded from one declaration in <c>Lembos.Core</c> under reserved identifiers. This
    /// service has nothing about them to push.
    /// <para>
    /// Skipping them is not only for tidiness. The sync makes Identity's role membership a copy of this service's, and
    /// Identity's own seed is what lets anyone administer a fresh installation at all. Take an installation upgraded
    /// from one whose administrator was seeded here without roles. The copy would strip the roles of the only account
    /// able to grant anything, on any event that touches that account. Adding the administrator to a group was enough.
    /// That is the same failure that the deprovisioning guard of ADR010 exists to prevent, arriving by a different
    /// route.
    /// </para>
    /// </remarks>
    private static WorkflowTrigger? SyncUser(
        Guid userId,
        string workflowType,
        string workflowIdPrefix,
        string? correlationId)
    {
        if (SeededPrincipals.Contains(userId))
            return null;

        return Trigger(
            // Every workflow touching one person shares a partition, including provisioning, so an
            // invitation is never overtaken by the role assignment that follows it a second later.
            partitionKey: $"user-{userId}",
            workflowType: workflowType,
            workflowIdPrefix: workflowIdPrefix,
            argument: workflowType == PlatformWorkflows.UserProvisioning
                ? new UserProvisioningRequest(userId)
                : new UserIdentitySyncRequest(userId),
            correlationId: correlationId);
    }

    /// <summary>A machine's sync, unless it is one the platform declares.</summary>
    /// <remarks>
    /// Identity's own seeder reconciles the declared accounts from the same declaration that this side seeds from.
    /// Their credentials are configuration that the seeder reads at start. A sync would find nothing it is allowed to
    /// write, and the seeder raises their creation again on every start.
    /// </remarks>
    private static WorkflowTrigger? SyncServiceAccount(Guid serviceAccountId, string? correlationId)
    {
        if (SeededPrincipals.Contains(serviceAccountId))
            return null;

        return Trigger(
            partitionKey: $"service-account-{serviceAccountId}",
            workflowType: PlatformWorkflows.ServiceAccountIdentitySync,
            workflowIdPrefix: "service-account-sync",
            argument: new ServiceAccountIdentitySyncRequest(serviceAccountId),
            correlationId: correlationId);
    }

    /// <param name="taskQueue">
    /// Which fleet serves it. It has a default rather than always being passed, because everything except provisioning
    /// is cross-service synchronization. A trigger on a queue that nothing polls builds up without anyone noticing.
    /// </param>
    /// <param name="workflowId">
    /// The workflow's id, where something must be able to address it later. Otherwise it is derived from the row.
    /// </param>
    private static WorkflowTrigger Trigger(
        string partitionKey,
        string workflowType,
        string workflowIdPrefix,
        object argument,
        string? correlationId,
        string? taskQueue = null,
        string? workflowId = null,
        DateTimeOffset? notBefore = null) =>
        WorkflowTrigger.Create(
            partitionKey: partitionKey,
            workflowType: workflowType,
            workflowIdPrefix: workflowIdPrefix,
            taskQueue: taskQueue ?? PlatformWorkflows.IdentitySyncQueue,
            argument: argument,
            correlationId: correlationId,
            workflowId: workflowId,
            notBefore: notBefore);
}
