using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Automation.Triggers;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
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

namespace Lembos.Orchestrator.Application.Tests.Automation.Triggers;

[TestClass]
public class WorkflowTriggerMapTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid RoleId = Guid.CreateVersion7();

    /// <summary>
    /// Every event that must start work, and the workflow it must start.
    /// </summary>
    /// <remarks>
    /// Enumerated rather than inferred. The whole mechanism is invisible when it is missing — a role
    /// assignment that never reaches Identity looks exactly like one that did, until somebody is refused
    /// something they were granted — so the list of obligations is a thing the build checks rather than a
    /// thing a reviewer remembers.
    /// </remarks>
    private static IEnumerable<object[]> EventsThatStartWork =>
    [
        [new UserCreatedDomainEvent(UserId, "a@b.test"), PlatformWorkflows.UserProvisioning, $"user-{UserId}"],
        [new UserNameChangedDomainEvent(UserId, "New Name", null), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new UserEmailChangedDomainEvent(UserId, "new@b.test", null), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new UserRoleAssignedDomainEvent(UserId, RoleId, "Maintainer"), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new UserRoleRemovedDomainEvent(UserId, RoleId, "Maintainer"), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new UserActivatedDomainEvent(UserId, null), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new UserArchivedDomainEvent(UserId, null), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new UserRestoredDomainEvent(UserId, null), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new GroupMemberAddedDomainEvent(Guid.CreateVersion7(), UserId), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new GroupMemberRemovedDomainEvent(Guid.CreateVersion7(), UserId), PlatformWorkflows.UserIdentitySync, $"user-{UserId}"],
        [new RoleCreatedDomainEvent(RoleId, "Reviewer", false, ["catalog:apis:read"]), PlatformWorkflows.RolePermissionsSync, $"role-{RoleId}"],
        [new RoleRenamedDomainEvent(RoleId, "Reviewer", null), PlatformWorkflows.RolePermissionsSync, $"role-{RoleId}"],
        [new RolePermissionsChangedDomainEvent(RoleId, "Reviewer", ["catalog:apis:read"]), PlatformWorkflows.RolePermissionsSync, $"role-{RoleId}"],
        [new RoleArchivedDomainEvent(RoleId, "Reviewer", null), PlatformWorkflows.RolePermissionsSync, $"role-{RoleId}"],
        [new RoleRestoredDomainEvent(RoleId, "Reviewer", null), PlatformWorkflows.RolePermissionsSync, $"role-{RoleId}"]
    ];

    /// <summary>
    /// The execution family, which is the other half of the same list and a different fleet.
    /// </summary>
    /// <remarks>
    /// Separate from the table above because the two differ in the thing that matters most about a trigger
    /// after its partition: which queue serves it. Work routed to the sync queue is a row nothing polls,
    /// and it accumulates in silence.
    /// </remarks>
    private static IEnumerable<object[]> EventsThatStartExecution =>
    [
        // Publishing an environment version makes its provision, partitioned by the environment so two publishes in
        // quick succession are provisioned in order (ADR012).
        [
            new EnvironmentVersionPublishedDomainEvent(EnvironmentId, "northwind/prod", VersionId, "2.0.0", null, ["eu-west"]),
            PlatformWorkflows.ProvisionEnvironmentVersion,
            $"environment-{EnvironmentId}"
        ],
        // A version's provision waits for its turn from when its gate is reached; work on the environment ending may let
        // it go. Both look at the environment's queue, one look at a time.
        [
            new GroupExecutionReachedDomainEvent(
                Guid.CreateVersion7(), Guid.CreateVersion7(), nameof(WorkflowType.Provision), 1, InstanceWorkflow.Keys.Gate,
                DeliveryEntityTypes.Environment, EnvironmentId, null, null, nameof(StepGroupType.Gate)),
            PlatformWorkflows.ProvisionQueue,
            $"provision-queue-{EnvironmentId}"
        ],
        [
            new WorkflowAttemptEndedDomainEvent(
                Guid.CreateVersion7(), nameof(WorkflowType.Drain), DeliveryEntityTypes.Environment, EnvironmentId, 1,
                nameof(AttemptStatus.Succeeded), null),
            PlatformWorkflows.ProvisionQueue,
            $"provision-queue-{EnvironmentId}"
        ],
        [
            new InstanceSpecVersionPublishedDomainEvent(Guid.CreateVersion7(), "Resource", SubjectId, VersionId, "1.0.0"),
            PlatformWorkflows.ResourceRelease,
            $"resource-{SubjectId}"
        ],
        // A resource's release passes its destinations in the Orchestrator: when one is reached, when people agree to one,
        // and when work on the resource ends. One look at a time per resource, so its releases' queue is decided once.
        [
            new GroupExecutionReachedDomainEvent(
                Guid.CreateVersion7(), Guid.CreateVersion7(), nameof(WorkflowType.Release), 1, "enter-prod",
                CatalogEntityTypes.Resource, SubjectId, null, null, nameof(StepGroupType.Destination)),
            PlatformWorkflows.ReleaseDestinations,
            $"release-destinations-{SubjectId}"
        ],
        [
            new StepApprovedDomainEvent(
                Guid.CreateVersion7(), Guid.CreateVersion7(), nameof(WorkflowType.Release), 1, "enter-prod",
                InstanceWorkflow.Keys.Policy, CatalogEntityTypes.Resource, SubjectId, 1, nameof(StepGroupType.Destination)),
            PlatformWorkflows.ReleaseDestinations,
            $"release-destinations-{SubjectId}"
        ],
        [
            new WorkflowAttemptEndedDomainEvent(
                Guid.CreateVersion7(), nameof(WorkflowType.Teardown), CatalogEntityTypes.Resource, SubjectId, 1,
                nameof(AttemptStatus.Succeeded), null),
            PlatformWorkflows.ReleaseDestinations,
            $"release-destinations-{SubjectId}"
        ],
        // A component's releases are looked at the same way: a rollback or a teardown ending may free a placement.
        [
            new WorkflowAttemptEndedDomainEvent(
                Guid.CreateVersion7(), nameof(WorkflowType.Release), CatalogEntityTypes.Component, SubjectId, 1,
                nameof(AttemptStatus.Succeeded), null),
            PlatformWorkflows.ReleaseDestinations,
            $"release-destinations-{SubjectId}"
        ],
        // A placement leaving a slot: where a drain waits for the slot to empty, the Orchestrator looks.
        [
            new WorkloadInstanceTerminatedDomainEvent(Guid.CreateVersion7(), $"Component:{SubjectId}", EnvironmentId, "de"),
            PlatformWorkflows.SlotEmptied,
            $"environment-{EnvironmentId}"
        ]
    ];

    [TestMethod]
    [DynamicData(nameof(EventsThatStartExecution))]
    public void For_MapsAnExecutionEventToItsWorkflowOnTheExecutionQueue(
        IDomainEvent domainEvent, string expectedWorkflow, string expectedPartition)
    {
        // When
        var trigger = WorkflowTriggerMap.For(domainEvent, correlationId: "trace-1");

        // Then
        Assert.IsNotNull(trigger, $"{domainEvent.GetType().Name} must start work");
        Assert.AreEqual(expectedWorkflow, trigger.WorkflowType);
        Assert.AreEqual(expectedPartition, trigger.PartitionKey);
        Assert.AreEqual(PlatformWorkflows.ExecutionQueue, trigger.TaskQueue);
        Assert.AreEqual("trace-1", trigger.CorrelationId);
    }

    private static readonly Guid ReleaseId = Guid.CreateVersion7();

    /// <summary>
    /// What frees the destinations of releases along a path whatever their subject (ADR015): a freeze lifted, releases
    /// resumed, a slot standing. Each looks at every release, in the partition of what freed them.
    /// </summary>
    private static IEnumerable<object[]> EventsThatFreeDestinations =>
    [
        [new EnvironmentReleasesUnfrozenDomainEvent(EnvironmentId, "prod"), $"environment-releases-{EnvironmentId}"],
        [new EnvironmentInstanceUpToDateDomainEvent(Guid.CreateVersion7(), EnvironmentId, "de"), $"environment-releases-{EnvironmentId}"],
        [new InstanceSpecReleasesResumedDomainEvent(SpecId, SubjectId), $"spec-releases-{SpecId}"]
    ];

    private static readonly Guid SpecId = Guid.CreateVersion7();

    // Why: a release waiting at a destination is held by something that has no release of its own; when it lifts,
    // every release is looked at, or the one waiting stays there until something else happens to it.
    [TestMethod]
    [DynamicData(nameof(EventsThatFreeDestinations))]
    public void For_WhatFreesADestination_LooksAtEveryRelease(IDomainEvent domainEvent, string partition)
    {
        var trigger = WorkflowTriggerMap.For(domainEvent, correlationId: null);

        Assert.IsNotNull(trigger, $"{domainEvent.GetType().Name} must look at the releases waiting");
        Assert.AreEqual(PlatformWorkflows.ReleaseDestinations, trigger.WorkflowType);
        Assert.AreEqual(partition, trigger.PartitionKey);
    }

    // Why: an edit sent before its post would find nothing to edit; the destination's partition orders it behind.
    [TestMethod]
    public void For_ASettledDelivery_EditsItsPost_BehindTheSendOnTheDestinationsPartition()
    {
        var delivery = Guid.CreateVersion7();
        var destination = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(new NotificationDeliverySettledDomainEvent(delivery, destination), correlationId: null)!;

        Assert.AreEqual(PlatformWorkflows.SettleNotificationDelivery, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.NotificationsQueue, trigger.TaskQueue);
        Assert.AreEqual($"notification-destination:{destination}", trigger.PartitionKey);
        Assert.AreEqual(
            new SettleNotificationDeliveryRequest(delivery),
            System.Text.Json.JsonSerializer.Deserialize<SettleNotificationDeliveryRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: the edit carries where the post is, so nothing is read again; on the destination's partition, it waits behind
    // the workflow that posted the code and recorded where.
    [TestMethod]
    public void For_ASettledCodePost_EditsIt_OnTheDestinationsPartition()
    {
        var destination = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new NotificationDestinationCodePostSettledDomainEvent(destination, "Group", "Slack", "C0CD7UZJ0DV", "1730390400.000100", Connected: true),
            correlationId: null)!;

        Assert.AreEqual(PlatformWorkflows.SettleNotificationDestinationCode, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.NotificationsQueue, trigger.TaskQueue);
        Assert.AreEqual($"notification-destination:{destination}", trigger.PartitionKey);
        Assert.AreEqual(
            new SettleNotificationDestinationCodeRequest(destination, "Group", "Slack", "C0CD7UZJ0DV", "1730390400.000100", Connected: true),
            System.Text.Json.JsonSerializer.Deserialize<SettleNotificationDestinationCodeRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: one webhook's events and its test share a partition, so they reach its endpoint in the order they were owed
    // and a slow endpoint holds up nobody else's — and the Notifier's queue is the one that holds its key.
    [TestMethod]
    public void For_AWebhookDeliveryOwed_SendsIt_OnTheWebhooksPartition()
    {
        var delivery = Guid.CreateVersion7();
        var webhook = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(new WebhookDeliveryOwedDomainEvent(delivery, webhook), correlationId: null)!;

        Assert.AreEqual(PlatformWorkflows.DeliverWebhook, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.NotificationsQueue, trigger.TaskQueue);
        Assert.AreEqual($"webhook:{webhook}", trigger.PartitionKey);
        Assert.AreEqual(
            new DeliverWebhookRequest(delivery),
            System.Text.Json.JsonSerializer.Deserialize<DeliverWebhookRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    [TestMethod]
    public void For_AWebhookTestAskedFor_VerifiesIt_OnTheWebhooksPartition()
    {
        var webhook = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new WebhookVerificationRequestedDomainEvent(webhook, "https://hooks.example.test"), correlationId: null)!;

        Assert.AreEqual(PlatformWorkflows.VerifyWebhook, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.NotificationsQueue, trigger.TaskQueue);
        Assert.AreEqual($"webhook:{webhook}", trigger.PartitionKey);
        Assert.AreEqual(
            new VerifyWebhookRequest(webhook),
            System.Text.Json.JsonSerializer.Deserialize<VerifyWebhookRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly Guid EnvironmentId = Guid.CreateVersion7();
    private static readonly Guid VersionId = Guid.CreateVersion7();

    [TestMethod]
    [DynamicData(nameof(EventsThatStartWork))]
    public void For_MapsAnObligingEventToItsWorkflow(
        IDomainEvent domainEvent, string expectedWorkflow, string expectedPartition)
    {
        // When
        var trigger = WorkflowTriggerMap.For(domainEvent, correlationId: "trace-1");

        // Then
        Assert.IsNotNull(trigger, $"{domainEvent.GetType().Name} must start work");
        Assert.AreEqual(expectedWorkflow, trigger.WorkflowType);
        Assert.AreEqual(expectedPartition, trigger.PartitionKey);
        Assert.AreEqual(PlatformWorkflows.IdentitySyncQueue, trigger.TaskQueue);
        Assert.AreEqual("trace-1", trigger.CorrelationId);
    }

    // Why: everything a person's account mirrors has to share one partition, or an invitation and the role
    // assignment that follows it a second later could be dispatched out of order — and there is no account
    // to put a claim on until the first has run.
    [TestMethod]
    public void For_PutsEveryWorkflowTouchingOnePersonInOnePartition()
    {
        // Given
        IDomainEvent[] aboutOnePerson =
        [
            new UserCreatedDomainEvent(UserId, "a@b.test"),
            new UserRoleAssignedDomainEvent(UserId, RoleId, "Maintainer"),
            new UserArchivedDomainEvent(UserId, null)
        ];

        // When
        var partitions = aboutOnePerson
            .Select(domainEvent => WorkflowTriggerMap.For(domainEvent, null)!.PartitionKey)
            .Distinct()
            .ToList();

        // Then
        Assert.HasCount(1, partitions);
    }

    // Why: an event with no cross-service consequence must produce nothing. A map that triggered on
    // everything would start a sync for each of the hundred-odd catalog events, and the cost of that is not
    // the wasted work but that the trigger table stops being a short list of things genuinely owed.
    [TestMethod]
    public void For_MapsAnEventWithNoCrossServiceConsequenceToNothing()
    {
        // Given — a role's description is not something Identity holds
        var described = new RoleCreatedDomainEvent(RoleId, "Reviewer", false, []);

        // When
        var trigger = WorkflowTriggerMap.For(described, null);
        var nothing = WorkflowTriggerMap.For(new GroupCreatedDomainEvent(Guid.CreateVersion7(), "platform"), null);

        // Then
        Assert.IsNotNull(trigger, "a new role does have to reach Identity");
        Assert.IsNull(nothing, "a group is not something Identity holds");
    }

    // Why: provisioning is what mints and sends an invitation link, and it re-reads the person first. Sent anywhere
    // else, a resend would either skip that re-read or need a second path that mints links.
    [TestMethod]
    public void For_AResentInvitation_ProvisionsThePersonAgain_InTheirPartition()
    {
        // Given
        var userId = Guid.CreateVersion7();

        // When
        var trigger = WorkflowTriggerMap.For(new UserInvitationResentDomainEvent(userId, null), null);

        // Then
        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.UserProvisioning, trigger.WorkflowType);
        Assert.AreEqual($"user-{userId}", trigger.PartitionKey);
    }

    // Why: a confirmation is the sync's own report that it finished. Mapped to a sync, each one would start the
    // next, which would confirm again — a person or role re-pushed to Identity forever.
    [TestMethod]
    public void For_ASyncsConfirmationStartsNoSync()
    {
        // When
        var person = WorkflowTriggerMap.For(new UserAccessSyncedDomainEvent(Guid.CreateVersion7(), 4), null);
        var role = WorkflowTriggerMap.For(new RoleAccessSyncedDomainEvent(RoleId, "Reviewer", 4), null);

        // Then
        Assert.IsNull(person);
        Assert.IsNull(role);
    }

    // Why: the sync mirrors this service's role membership onto Identity, and the administrator principal is
    // seeded here with no roles — Identity seeds that account with Administrator, which is what makes a fresh
    // installation administrable. Triggering on it would strip the only account able to grant anything, from
    // any event that touched it. Adding the administrator to a group was enough to do it.
    [TestMethod]
    public void For_DoesNotTriggerOnThePlatformsOwnSeededPrincipals()
    {
        // Then
        Assert.IsNull(WorkflowTriggerMap.For(
            new GroupMemberAddedDomainEvent(Guid.CreateVersion7(), GlobalAdminUser.Id), null));

        Assert.IsNull(WorkflowTriggerMap.For(
            new UserRoleRemovedDomainEvent(GlobalAdminUser.Id, RoleId, "Administrator"), null));

        Assert.IsNull(WorkflowTriggerMap.For(
            new UserArchivedDomainEvent(PlatformPrincipal.Id, null), null));

        Assert.IsNull(WorkflowTriggerMap.For(
            new UserCreatedDomainEvent(BuiltInServiceAccounts.All[0].Id, "svc@lembos.test"), null));
    }

    // Why: a team's machine exists in Identity only because this sync carries it there, and every change to
    // it — the key set above all — has to reach the same partition so a key change is never overtaken by
    // the creation it followed. The declared accounts are reconciled by Identity's own seeder and must not
    // be synced: a sync would find nothing it is allowed to write, and the seeder re-raises their creation
    // on every start.
    [TestMethod]
    public void For_SyncsATeamsMachine_AndNotThePlatformsOwn()
    {
        // Given
        var owned = Guid.CreateVersion7();

        // When
        var created = WorkflowTriggerMap.For(new ServiceAccountCreatedDomainEvent(owned, "GitHub Actions"), null);
        var keyAdded = WorkflowTriggerMap.For(new ServiceAccountKeyAddedDomainEvent(owned, "kid"), null);
        var keyRemoved = WorkflowTriggerMap.For(new ServiceAccountKeyRemovedDomainEvent(owned, "kid"), null);
        var declared = WorkflowTriggerMap.For(
            new ServiceAccountKeyAddedDomainEvent(BuiltInServiceAccounts.ExecutionAgent.Id, "kid"), null);

        // Then
        Assert.IsNotNull(created);
        Assert.IsNotNull(keyAdded);
        Assert.AreEqual(PlatformWorkflows.ServiceAccountIdentitySync, created.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.IdentitySyncQueue, created.TaskQueue);
        Assert.AreEqual(created.PartitionKey, keyAdded.PartitionKey);
        Assert.AreEqual(created.PartitionKey, keyRemoved?.PartitionKey);
        Assert.IsNull(declared);
    }

    // Why: built-in roles are re-seeded on every startup, which re-raises their created and
    // permissions-changed events — and Identity refuses to re-scope them, because the set Administrator
    // carries is what lets the seeded admin recover the platform. Triggering on them would leave rows that
    // can never succeed and are never dropped, which is exactly what would make the stuck-trigger gauge
    // useless.
    [TestMethod]
    public void For_DoesNotTriggerOnTheRolesThePlatformShipsWith()
    {
        // Given
        var builtIn = BuiltInRoles.All[0];

        // Then — whether the event says so, and when it does not
        Assert.IsNull(WorkflowTriggerMap.For(
            new RoleCreatedDomainEvent(builtIn.Id, builtIn.Name, IsBuiltIn: true, []), null));

        Assert.IsNull(WorkflowTriggerMap.For(
            new RolePermissionsChangedDomainEvent(builtIn.Id, builtIn.Name, ["catalog:apis:read"]), null));
    }

    // Why: the payload is resolved by another process, so the type name has to carry its assembly. FullName
    // — which is what the audit log stores, and the obvious thing to copy — cannot be loaded.
    [TestMethod]
    public void For_RecordsAnAssemblyQualifiedPayloadTypeThatResolves()
    {
        // When
        var trigger = WorkflowTriggerMap.For(new UserActivatedDomainEvent(UserId, null), null)!;

        // Then
        var resolved = Type.GetType(trigger.PayloadType);
        Assert.AreEqual(typeof(UserIdentitySyncRequest), resolved);
    }

    // Why: a check owed and never started leaves a subject showing "checking" forever and a draft that can never
    // be published. Every subject's request has to reach the one workflow, on the queue that routes it.
    [TestMethod]
    public void EveryCheckRequest_StartsTheConnectionCheck_ForItsSubject()
    {
        var targetId = Guid.CreateVersion7();
        var versionId = Guid.CreateVersion7();
        var credentialId = Guid.CreateVersion7();

        (IDomainEvent Event, ConnectionCheckSubject Subject, Guid SubjectId)[] cases =
        [
            (new ExecutionTargetCheckRequestedDomainEvent(targetId, "platform/aws"),
                ConnectionCheckSubject.ExecutionTarget, targetId),
            (new BlueprintVersionCheckRequestedDomainEvent(Guid.CreateVersion7(), versionId, "1.0.0"),
                ConnectionCheckSubject.BlueprintVersion, versionId),
            (new CredentialCheckRequestedDomainEvent(credentialId, "platform/github"),
                ConnectionCheckSubject.Credential, credentialId)
        ];

        foreach (var (domainEvent, subject, subjectId) in cases)
        {
            var trigger = WorkflowTriggerMap.For(domainEvent, correlationId: null);

            Assert.IsNotNull(trigger, domainEvent.EventName);
            Assert.AreEqual(PlatformWorkflows.StartConnectionCheck, trigger.WorkflowType);
            Assert.AreEqual($"check-{subjectId}", trigger.PartitionKey);
            Assert.AreEqual(
                new StartConnectionCheckRequest(subject, subjectId),
                System.Text.Json.JsonSerializer.Deserialize<StartConnectionCheckRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
        }
    }

    // Why: an attempt opened and never run leaves a check "running" forever, and one run twice probes twice; its id is
    // of the workflow and the attempt, so a redelivered start finds the one already running.
    [TestMethod]
    public void ACheckAttempt_RunsOnTheExecutionQueue_UnderAnIdOfItsWorkflowAndNumber()
    {
        var workflowId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new WorkflowAttemptStartedDomainEvent(workflowId, "CheckConnection", "execution-target", Guid.CreateVersion7(), 2),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.CheckConnection, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.ExecutionQueue, trigger.TaskQueue);
        Assert.AreEqual($"check-connection-{workflowId:N}-2", trigger.WorkflowId);
        Assert.AreEqual(new CheckConnectionRequest(workflowId, 2),
            System.Text.Json.JsonSerializer.Deserialize<CheckConnectionRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: only reaching an instance step group starts it. A group reached but never started would leave the plan
    // pending forever, and a group started twice would take its state lock twice. The id names the workflow, the
    // attempt and the group, so a repeated start finds the running one and a retry starts its own.
    [TestMethod]
    public void AReachedInstanceStepGroup_StartsItsPlanHalf_UnderAnIdOfItsWorkflowAttemptAndGroup()
    {
        var workflowId = Guid.CreateVersion7();
        var executionId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new GroupExecutionReachedDomainEvent(
                executionId, workflowId, "Provision", 2, "slot-eu", "resource", Guid.CreateVersion7(), Guid.CreateVersion7()),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.InstanceStepGroupPlan, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.ExecutionQueue, trigger.TaskQueue);
        Assert.AreEqual($"{workflowId:N}-2-slot-eu-plan", trigger.WorkflowId);
        Assert.AreEqual($"workflow-{workflowId}", trigger.PartitionKey);
        Assert.AreEqual(new InstanceStepGroupRequest(workflowId, 2, executionId),
            System.Text.Json.JsonSerializer.Deserialize<InstanceStepGroupRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: a drain is the Orchestrator's to pass, not the worker's. Reached, it looks at its slot at once, which may be
    // empty already; a worker started for it would find no tool to run.
    [TestMethod]
    public void AReachedDrain_LooksAtItsSlot_AndStartsNoPlan()
    {
        var workflowId = Guid.CreateVersion7();
        var executionId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new GroupExecutionReachedDomainEvent(
                executionId, workflowId, "Drain", 1, "drain-eu", "environment", Guid.CreateVersion7(), Guid.CreateVersion7(),
                GroupType: "Drain"),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.PassEmpty, trigger.WorkflowType);
        Assert.AreEqual($"workflow-{workflowId}", trigger.PartitionKey);
        Assert.AreEqual(new PassEmptyRequest(executionId),
            System.Text.Json.JsonSerializer.Deserialize<PassEmptyRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: a partition's triggers are taken oldest first, and one due later is not taken before its time. Written into
    // the workflow's or the environment's partition, a grace or a drain's deadline would hold back everything after it:
    // a cancelled teardown would not end for a week, and the environment would not release until the deadline.
    [TestMethod]
    public void ATriggerDueLater_IsDueThen_InAPartitionOfItsOwn()
    {
        var workflowId = Guid.CreateVersion7();
        var executionId = Guid.CreateVersion7();
        var slotId = Guid.CreateVersion7();
        var due = DateTimeOffset.UtcNow.AddDays(7);

        var grace = WorkflowTriggerMap.For(
            new GroupExecutionReachedDomainEvent(
                executionId, workflowId, "Teardown", 1, "slot-eu", "resource", Guid.CreateVersion7(), Guid.CreateVersion7(),
                NotBefore: due, GroupType: "Teardown"),
            correlationId: null)!;
        var overdue = WorkflowTriggerMap.For(
            new EnvironmentInstanceSlotStateChangedDomainEvent(slotId, EnvironmentId, "eu", "Schedulable", "Draining", due, null),
            correlationId: null)!;

        Assert.AreEqual(PlatformWorkflows.PassGrace, grace.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.DrainOverdue, overdue.WorkflowType);
        Assert.AreEqual(new DrainOverdueRequest(slotId, due),
            System.Text.Json.JsonSerializer.Deserialize<DrainOverdueRequest>(overdue.Payload, WorkflowTrigger.ArgumentJson));

        foreach (var trigger in new[] { grace, overdue })
        {
            Assert.IsGreaterThanOrEqualTo(due.AddMilliseconds(-1), trigger.LeasedUntil);
            Assert.AreNotEqual($"workflow-{workflowId}", trigger.PartitionKey);
            Assert.AreNotEqual($"environment-{EnvironmentId}", trigger.PartitionKey);
        }

        // A drain with no deadline has nothing to be late for.
        Assert.IsNull(WorkflowTriggerMap.For(
            new EnvironmentInstanceSlotStateChangedDomainEvent(slotId, EnvironmentId, "eu", "Schedulable", "Draining", null, null),
            correlationId: null));
    }

    // Why: a grace a person skipped must start the plan half exactly as one waited out does, or the teardown would wait
    // for a trigger that never comes.
    [TestMethod]
    [DataRow(nameof(StepStatus.Succeeded))]
    [DataRow(nameof(StepStatus.Skipped))]
    public void AGraceThatPasses_OrIsSkipped_StartsThePlanHalf(string status)
    {
        var workflowId = Guid.CreateVersion7();
        var executionId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new StepExecutionChangedDomainEvent(
                executionId, workflowId, "Teardown", 1, "resource-eu", InstanceWorkflow.Keys.Grace,
                nameof(WorkflowStepType.AwaitGrace), status, "Teardown", Reached: true),
            correlationId: null)!;

        Assert.AreEqual(PlatformWorkflows.InstanceStepGroupPlan, trigger.WorkflowType);
        Assert.AreEqual(new InstanceStepGroupRequest(workflowId, 1, executionId),
            System.Text.Json.JsonSerializer.Deserialize<InstanceStepGroupRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: a check's and an inspect's groups are run by one workflow per attempt. Starting a workflow per group as well
    // would run each group twice.
    [TestMethod]
    public void AReachedGroupOfAnotherWorkflowType_StartsNothing()
    {
        Assert.IsNull(WorkflowTriggerMap.For(
            new GroupExecutionReachedDomainEvent(
                Guid.CreateVersion7(), Guid.CreateVersion7(), "CheckConnection", 1, "target", "execution-target",
                Guid.CreateVersion7(), InstanceId: null),
            correlationId: null));
    }

    // Why: a gate only queues, and its turn is the Orchestrator's to pass. A worker started for it would find no place to
    // work on and fail the gate.
    [TestMethod]
    public void AReachedGate_StartsNothing()
    {
        Assert.IsNull(WorkflowTriggerMap.For(
            new GroupExecutionReachedDomainEvent(
                Guid.CreateVersion7(), Guid.CreateVersion7(), "Provision", 1, "gate", "resource", Guid.CreateVersion7(),
                InstanceId: null),
            correlationId: null));
    }

    // Why: a release's entry gate has a policy step too, which waits for the people on-release policy asks for. Its
    // passing is the Orchestrator's to act on; read as an instance's policy step, it would start an apply half for a
    // group that runs no tool.
    [TestMethod]
    public void ADestinationsPolicyPassing_StartsNothingOnTheWorker()
    {
        var trigger = WorkflowTriggerMap.For(
            new StepExecutionChangedDomainEvent(
                Guid.CreateVersion7(), Guid.CreateVersion7(), nameof(WorkflowType.Release), 1, "enter-prod",
                InstanceWorkflow.Keys.Policy, nameof(WorkflowStepType.EvaluatePolicy), nameof(StepStatus.Succeeded),
                GroupType: nameof(StepGroupType.Destination), Reached: true),
            correlationId: null);

        Assert.IsNull(trigger);
    }

    /// <summary>The policy step of group <c>slot-eu</c> moving to <paramref name="status"/>, as its execution says it.</summary>
    private static StepExecutionChangedDomainEvent PolicyStepChanged(
        Guid executionId,
        Guid workflowId,
        string status,
        string workflowType = nameof(WorkflowType.Provision),
        string groupType = nameof(StepGroupType.Provision),
        bool reached = true,
        string stepType = nameof(WorkflowStepType.EvaluatePolicy)) =>
        new(executionId, workflowId, workflowType, 1, "slot-eu", InstanceWorkflow.Keys.Policy, stepType, status, groupType, reached);

    // Why: the apply half starts only once the policy step has passed. Started on anything else, it would apply a plan
    // nobody agreed to, or a blocked one, or never start after nobody was asked.
    [TestMethod]
    [DataRow("Succeeded", true)]
    [DataRow("Inactive", true)]
    [DataRow("Skipped", true)]
    [DataRow("Waiting", false)]
    [DataRow("Rejected", false)]
    [DataRow("Failed", false)]
    [DataRow("Running", false)]
    public void APolicyStepThatPassed_StartsTheApplyHalf(string status, bool starts)
    {
        var workflowId = Guid.CreateVersion7();
        var executionId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(PolicyStepChanged(executionId, workflowId, status), correlationId: null);

        if (!starts)
        {
            Assert.IsNull(trigger);
            return;
        }

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.InstanceStepGroupApply, trigger.WorkflowType);
        Assert.AreEqual($"{workflowId:N}-1-slot-eu-apply", trigger.WorkflowId);
        Assert.AreEqual($"workflow-{workflowId}", trigger.PartitionKey);
        Assert.AreEqual(new InstanceStepGroupRequest(workflowId, 1, executionId),
            System.Text.Json.JsonSerializer.Deserialize<InstanceStepGroupRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: every group that changes an instance has its policy step before the change: a provision's, a release's and a
    // teardown's, a drain's slot level among them. One left out would plan, pass policy and never apply.
    [TestMethod]
    [DataRow(nameof(WorkflowType.Provision), nameof(StepGroupType.Provision))]
    [DataRow(nameof(WorkflowType.Release), nameof(StepGroupType.Release))]
    [DataRow(nameof(WorkflowType.Release), nameof(StepGroupType.Teardown))]
    [DataRow(nameof(WorkflowType.Teardown), nameof(StepGroupType.Teardown))]
    [DataRow(nameof(WorkflowType.Drain), nameof(StepGroupType.Teardown))]
    public void APolicyStepPassing_StartsTheApplyHalf_InEveryGroupThatChangesAnInstance(string workflowType, string groupType)
    {
        foreach (var status in new[] { nameof(StepStatus.Succeeded), nameof(StepStatus.Inactive), nameof(StepStatus.Skipped) })
        {
            var trigger = WorkflowTriggerMap.For(
                PolicyStepChanged(Guid.CreateVersion7(), Guid.CreateVersion7(), status, workflowType, groupType),
                correlationId: null);

            Assert.AreEqual(PlatformWorkflows.InstanceStepGroupApply, trigger?.WorkflowType, $"{workflowType} {groupType} {status}");
        }
    }

    // Why: a group passed over whole before it was reached — a slot whose placement is gone, a level that stands as asked
    // — has every step marked inactive, its policy step among them. Read as a pass, it would start an apply half for a
    // group that never planned.
    [TestMethod]
    [DataRow(nameof(WorkflowType.Provision), nameof(StepGroupType.Provision))]
    [DataRow(nameof(WorkflowType.Release), nameof(StepGroupType.Release))]
    [DataRow(nameof(WorkflowType.Teardown), nameof(StepGroupType.Teardown))]
    public void APolicyStepOfAGroupNeverReached_StartsNothing(string workflowType, string groupType)
    {
        foreach (var status in new[] { nameof(StepStatus.Succeeded), nameof(StepStatus.Inactive), nameof(StepStatus.Skipped) })
        {
            Assert.IsNull(
                WorkflowTriggerMap.For(
                    PolicyStepChanged(Guid.CreateVersion7(), Guid.CreateVersion7(), status, workflowType, groupType, reached: false),
                    correlationId: null),
                $"{workflowType} {groupType} {status}");
        }
    }

    // Why: a preview stops after its policy step and changes nothing. An apply half started for it would try to change
    // an instance that was only asked about.
    [TestMethod]
    public void APreviewsPolicyStepPassing_StartsNothing()
    {
        Assert.IsNull(WorkflowTriggerMap.For(
            PolicyStepChanged(
                Guid.CreateVersion7(), Guid.CreateVersion7(), nameof(StepStatus.Succeeded),
                nameof(WorkflowType.DraftVersionPreview), nameof(StepGroupType.Preview)),
            correlationId: null));
    }

    // Why: a group cancelled at rest has already ended, and nothing runs to stop. Only a cancel while a step runs asks the
    // worker, after the halves it may have to stop, in the same partition.
    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void ACancelWhileAStepRuns_AsksTheWorkerToStop(bool atRest, bool asks)
    {
        var workflowId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new GroupExecutionCancellationRequestedDomainEvent(
                Guid.CreateVersion7(), workflowId, "Provision", 1, "slot-eu", "Wrong version.", atRest),
            correlationId: null);

        Assert.AreEqual(asks, trigger is not null);
        if (trigger is not null)
        {
            Assert.AreEqual(PlatformWorkflows.InstanceStepGroupCancel, trigger.WorkflowType);
            Assert.AreEqual($"{workflowId:N}-1-slot-eu-cancel", trigger.WorkflowId);
            Assert.AreEqual($"workflow-{workflowId}", trigger.PartitionKey);
        }
    }

    // Why: an attempt ends only once its last group has; a group's end that reached nothing would leave it running.
    [TestMethod]
    public void AGroupsEnd_AdvancesItsWorkflow_OneDecisionAtATime()
    {
        var workflowId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new GroupExecutionEndedDomainEvent(
                Guid.CreateVersion7(), workflowId, "CheckConnection", 1, "target", "Succeeded", "execution-target",
                Guid.CreateVersion7(), InstanceId: null),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.WorkflowProgress, trigger.WorkflowType);
        Assert.AreEqual($"workflow-{workflowId}", trigger.PartitionKey);
    }

    // Why: an ask made while a check ran is answered by nobody unless the check's end looks for it.
    [TestMethod]
    public void ACheckEnding_LooksAgainForItsSubject()
    {
        var subjectId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new WorkflowAttemptEndedDomainEvent(Guid.CreateVersion7(), "CheckConnection", "credential", subjectId, 1, "Succeeded", null),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.StartConnectionCheck, trigger.WorkflowType);
        Assert.AreEqual(new StartConnectionCheckRequest(ConnectionCheckSubject.Credential, subjectId),
            System.Text.Json.JsonSerializer.Deserialize<StartConnectionCheckRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: a reading owed and an import asked are both made into an inspect here, one at a time per level; one that
    // reached nothing would leave the author's sheet waiting on a reading nobody makes.
    [TestMethod]
    public void AReadingOrAnImportAsked_MakesTheLevelsInspect_OneAtATimePerLevel()
    {
        var sourceInterfaceId = Guid.CreateVersion7();
        IDomainEvent[] asks =
        [
            new SourceInterfaceReadRequestedDomainEvent(sourceInterfaceId, Guid.CreateVersion7(), "Slot"),
            new SourceInterfaceImportRequestedDomainEvent(sourceInterfaceId, Guid.CreateVersion7(), null, "git:x", true, false),
            new WorkflowAttemptEndedDomainEvent(Guid.CreateVersion7(), "InspectChart", "source-interface", sourceInterfaceId, 1, "Succeeded", null)
        ];

        foreach (var ask in asks)
        {
            var trigger = WorkflowTriggerMap.For(ask, correlationId: null);

            Assert.IsNotNull(trigger, ask.EventName);
            Assert.AreEqual(PlatformWorkflows.StartInspect, trigger.WorkflowType);
            Assert.AreEqual($"inspect-{sourceInterfaceId}", trigger.PartitionKey);
            Assert.AreEqual(new StartInspectRequest(sourceInterfaceId),
                System.Text.Json.JsonSerializer.Deserialize<StartInspectRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
        }
    }

    // Why: an inspect opened and never run leaves a reading "running" forever; its id is of the workflow and the
    // attempt, so a redelivered start finds the one already running.
    [TestMethod]
    public void AnInspectAttempt_RunsOnTheExecutionQueue_UnderAnIdOfItsWorkflowAndNumber()
    {
        var workflowId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new WorkflowAttemptStartedDomainEvent(workflowId, "InspectModule", "source-interface", Guid.CreateVersion7(), 1),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.Inspect, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.ExecutionQueue, trigger.TaskQueue);
        Assert.AreEqual($"inspect-{workflowId:N}-1", trigger.WorkflowId);
        Assert.AreEqual(new InspectRequest(workflowId, 1),
            System.Text.Json.JsonSerializer.Deserialize<InspectRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: an ask that reached nothing leaves the Docs tab saying "Reading" with no read coming; one decided anywhere
    // but in order per documentation could start two reads at once.
    [TestMethod]
    public void AReadAsked_StartsTheDocumentationsRead_OneAtATime()
    {
        var documentationId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new DocumentationReadRequestedDomainEvent(documentationId, CatalogEntityTypes.Component, Guid.CreateVersion7(), "x"),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.StartDocumentationRead, trigger.WorkflowType);
        Assert.AreEqual($"documentation-{documentationId}", trigger.PartitionKey);
        Assert.AreEqual(new StartDocumentationReadRequest(documentationId),
            System.Text.Json.JsonSerializer.Deserialize<StartDocumentationReadRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }

    // Why: the read runs under an id of its own, so a redelivered start finds the read already running.
    [TestMethod]
    public void AReadStarted_RunsOnTheExecutionQueue_UnderAnIdOfTheRead()
    {
        var documentationId = Guid.CreateVersion7();
        var readId = Guid.CreateVersion7();

        var trigger = WorkflowTriggerMap.For(
            new DocumentationReadStartedDomainEvent(documentationId, CatalogEntityTypes.Component, Guid.CreateVersion7(), readId),
            correlationId: null);

        Assert.IsNotNull(trigger);
        Assert.AreEqual(PlatformWorkflows.ReadDocumentation, trigger.WorkflowType);
        Assert.AreEqual(PlatformWorkflows.ExecutionQueue, trigger.TaskQueue);
        Assert.AreEqual($"read-documentation-{readId:N}", trigger.WorkflowId);
        Assert.AreEqual(new ReadDocumentationRequest(documentationId, readId),
            System.Text.Json.JsonSerializer.Deserialize<ReadDocumentationRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson));
    }
}
