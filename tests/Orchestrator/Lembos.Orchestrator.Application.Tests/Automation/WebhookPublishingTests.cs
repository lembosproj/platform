using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Automation.Webhooks.Events;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Lembos.WorkflowTriggers;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation;

/// <summary>
/// What a commit's events owe a group's webhooks: the catalog's event, as a CloudEvent, to every connected webhook that
/// wants it along the owner's chain — and nothing twice (ADR020).
/// </summary>
[TestClass]
public class WebhookPublishingTests
{
    private static readonly WebhookSourceConfiguration Portal = new(new Uri("https://portal.example.test"));

    private OrchestratorDatabase _database = null!;
    private DeliveryScenario _scenario = null!;
    private Guid _above;

    [TestInitialize]
    public async Task Setup()
    {
        _database = new OrchestratorDatabase();
        _scenario = await DeliveryScenario.SeedAsync(_database);

        var above = new Group("organisation");
        _database.Context.Groups.Add(above);
        await _database.Context.SaveChangesAsync();
        _scenario.Owner.ChangeParent(above.Id, [above.Id], null);
        await _database.Context.SaveChangesAsync();
        _above = above.Id;
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<Webhook> WebhookAsync(
        Guid groupId,
        string url,
        bool connected = true,
        bool includeSubgroups = true,
        IReadOnlyList<Guid>? environmentIds = null,
        IReadOnlyList<EntityRef>? subjectIds = null,
        params string[] eventTypes)
    {
        await using var context = _database.NewContext();

        var key = SigningKeyCredential.Generate(
            QualifiedName.In(WebhookSigningKeysNamespace, $"signing-key-{Guid.NewGuid():N}"[..24]),
            new ProtectedSecret("protected:whsec_test", "test", DateTimeOffset.UtcNow), groupId, null, null);
        context.Credentials.Add(key);

        var webhook = new Webhook(
            groupId, "deploy-bot", url, key.Id, eventTypes.Length > 0 ? eventTypes : [WebhookEventTypes.GroupFailed],
            includeSubgroups, environmentIds, subjectIds, null);

        if (connected)
            webhook.ConnectByAnswer(webhook.Url, DateTimeOffset.UtcNow);

        context.Webhooks.Add(webhook);
        await context.SaveChangesAsync();
        return webhook;
    }

    private const string WebhookSigningKeysNamespace = "webhooks";

    private static PublishWebhookEventsCommandHandler Handler(OrchestratorDbContext context, WebhookSourceConfiguration? source = null) =>
        new(new WebhookRepository(context),
            new WebhookDeliveryRepository(context),
            new GroupRepository(context),
            new AuditLogRepository(context),
            new GroupExecutionRepository(context),
            new WorkflowRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new EnvironmentInstanceRepository(context),
            new WorkloadInstanceRepository(context),
            new EnvironmentRepository(context),
            new ExecutionTargetRepository(context),
            new CredentialRepository(context),
            new BlueprintRepository(context),
            source ?? Portal,
            TimeProvider.System);

    /// <summary>Commits <paramref name="change"/>, then publishes what its commit owed, as the trigger would.</summary>
    private async Task<int> CommitAndPublishAsync(Func<OrchestratorDbContext, Task> change, WebhookSourceConfiguration? source = null)
    {
        await using (var writing = _database.NewContext())
        {
            await change(writing);
            await writing.SaveChangesAsync();
        }

        await using var context = _database.NewContext();
        var owed = await context.WorkflowTriggers
            .Where(trigger => trigger.WorkflowType == PlatformWorkflows.PublishWebhookEvents)
            .ToListAsync();
        var published = 0;

        foreach (var trigger in owed)
        {
            var request = JsonSerializer.Deserialize<PublishWebhookEventsRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson)!;
            published += await Handler(context, source).Handle(new PublishWebhookEventsCommand(request.Events), CancellationToken.None);
            context.WorkflowTriggers.Remove(trigger);
        }

        await context.SaveChangesAsync();
        return published;
    }

    /// <summary>
    /// The scenario's resource applied as its actor asked, its group planned; what that commit owed is published.
    /// </summary>
    private async Task<(Guid WorkflowId, Guid GroupExecutionId)> PlannedAsync(WebhookSourceConfiguration? source = null)
    {
        var planned = await ResourceApplies.PlannedAsync(_database, _scenario, _scenario.ActorId);
        await CommitAndPublishAsync(_ => Task.CompletedTask, source);
        return planned;
    }

    private static async Task<GroupExecution> GroupAsync(OrchestratorDbContext context, Guid groupId) =>
        (await new GroupExecutionRepository(context).GetAsync(groupId))!;

    private Task FailAsync(Guid groupId, string reason = "the plan could not be applied") =>
        CommitAndPublishAsync(async context =>
            FailAtNextStep(await GroupAsync(context, groupId), reason));

    /// <summary>
    /// Fails <paramref name="group"/> at its next step, as the worker reports it: a policy step where no policy applies
    /// is passed first, and the steps after the failed one are never reached.
    /// </summary>
    private static void FailAtNextStep(GroupExecution group, string reason)
    {
        var next = Next(group);

        if (next.Type == WorkflowStepType.EvaluatePolicy)
        {
            group.CompletePolicyStep(
                next.StepKey, new EvaluatePolicyReport([PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.PreDeploy], []),
                null);
            next = Next(group);
        }

        group.StartStep(next.StepKey, null);
        group.FailStep(next.StepKey, reason, null);

        foreach (var rest in group.Steps.Where(step => !step.IsEnded).ToList())
            group.MarkStepInactive(rest.StepKey, "Not reached: a step before it did not pass.", null);

        // Read back, a group's steps come in no order: the next is the one whose steps before it have all passed.
        static StepExecution Next(GroupExecution group) =>
            group.Steps.First(step => !step.IsEnded
                                      && step.DependsOn.All(key => group.Steps.Single(each => each.StepKey == key).HasPassed));
    }

    /// <summary>
    /// A provision of the scenario's slot level, asked for by its actor, its group reached: a person's apply has no
    /// gate. Not committed.
    /// </summary>
    private (ProvisionWorkflow Provision, GroupExecution Group) SlotLevelReached()
    {
        var provision = ProvisionWorkflow.For(
            _scenario.Environment.ToRef(),
            [
                new ProvisionStepGroup(
                    InstanceType.Slot, EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, _scenario.SlotInstance.Id),
                    _scenario.Environment.ToRef(), _scenario.SlotName, BlueprintToolType.Terraform,
                    _scenario.BlueprintVersionRef(), environmentVersionRef: null, specVersionRef: null)
            ],
            _scenario.ActorId);

        var group = new GroupExecution(
            provision, provision.LatestAttempt!, provision.InstanceStepGroups.Single(), _scenario.ActorId);

        return (provision, group);
    }

    /// <summary>
    /// A release of the scenario's resource along a path into its environment, its entry gate reached: its policy step
    /// is next. Not committed.
    /// </summary>
    private (ReleaseWorkflow Release, GroupExecution Entry) EntryReached()
    {
        var versionRef = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, Guid.CreateVersion7());
        var entering = DestinationStepGroup.Entering(
            "here", _scenario.Environment.ToRef(), _scenario.Environment.Name.ToString(), isProduction: true, after: []);
        var deploy = ReleaseStepGroup.AtDestination(
            entering, InstanceType.Resource, _scenario.SlotName, BlueprintToolType.Terraform, _scenario.BlueprintVersionRef(),
            null, versionRef);
        var release = ReleaseWorkflow.AlongPath(
            _scenario.Resource.ToRef(), versionRef,
            [entering, deploy, DestinationStepGroup.Exiting(entering, _scenario.Environment.Name.ToString(), [deploy.Key])],
            _scenario.ActorId, "checkout/checkout-db-1.0.0");

        return (release, new GroupExecution(release, release.LatestAttempt!, entering, _scenario.ActorId));
    }

    /// <summary>The promotion-time policy an entry gate asks: one person agrees for it.</summary>
    private static readonly Guid PromotionReview = Guid.CreateVersion7();

    /// <summary>
    /// <see cref="EntryReached"/>, its policy step asking promotion-time policy, which asks one person from the group that
    /// owns the work or a group above it to agree. What that commit owed is published.
    /// </summary>
    private async Task<(Guid WorkflowId, GroupExecution Entry)> EntryAwaitingApprovalAsync()
    {
        var (release, entry) = EntryReached();

        await CommitAndPublishAsync(context =>
        {
            entry.AskApprovals(
                InstanceWorkflow.Keys.Policy,
                new EvaluatePolicyReport(
                    [PolicyEvaluationPhase.PromotionTime],
                    [
                        new PolicyEvaluation(
                            PromotionReview, Guid.CreateVersion7(), "promotion-review", PolicyEvaluationPhase.PromotionTime,
                            PolicyEnforcement.Enforce, "a second person agrees", PolicyOutcome.Pass, null, requiredApprovals: 1,
                            approverScope: ApproverScope.OwningGroupAndAbove)
                    ]),
                null);
            context.Workflows.Add(release);
            context.GroupExecutions.Add(entry);
            return Task.CompletedTask;
        });

        return (release.Id, entry);
    }

    private async Task<List<WebhookDelivery>> DeliveriesAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.WebhookDeliveries.AsNoTracking().ToListAsync();
    }

    [TestMethod]
    public async Task AGroupFailing_ReachesItsOwnersWebhook_AsTheCatalogsCloudEvent()
    {
        // Given
        var webhook = await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/a");
        var (workflowId, groupId) = await PlannedAsync();

        // When
        await FailAsync(groupId);

        // Then
        var delivery = (await DeliveriesAsync()).Single();
        var body = JsonNode.Parse(delivery.Body)!.AsObject();
        Assert.AreEqual(webhook.Id, delivery.WebhookId);
        Assert.AreEqual(WebhookEventTypes.GroupFailed, delivery.EventType);
        Assert.AreEqual("1.0", (string)body["specversion"]!);
        Assert.AreEqual(delivery.EventId, (string)body["id"]!);
        Assert.AreEqual("https://portal.example.test", (string)body["source"]!);
        Assert.AreEqual(WebhookEventTypes.GroupFailed, (string)body["type"]!);
        Assert.AreEqual($"{AutomationEntityTypes.GroupExecution}/{groupId}", (string)body["subject"]!);
        Assert.AreEqual("application/json", (string)body["datacontenttype"]!);
        Assert.AreEqual(WebhookEventCatalog.Of(WebhookEventTypes.GroupFailed).DataSchema, (string)body["dataschema"]!);
        Assert.AreEqual(groupId, (Guid)body["data"]!["groupExecutionId"]!);
        Assert.AreEqual("the plan could not be applied", (string)body["data"]!["reason"]!);
        Assert.AreEqual(_scenario.Resource.Name.ToString(), (string)body["data"]!["subject"]!["name"]!);
        Assert.AreEqual(_scenario.OwnerId, (Guid)body["data"]!["owner"]!["id"]!);
        Assert.AreEqual(
            $"https://portal.example.test/go?type=resource&id={_scenario.Resource.Id}&workflow={workflowId}",
            (string)body["data"]!["link"]!);
    }

    // Why: a webhook still waiting for its endpoint, one paused, and one not sent the type must all hear nothing — each
    // is the setting its team chose.
    [TestMethod]
    public async Task OnlyAConnectedUnpausedWebhookSentTheType_IsOwedIt()
    {
        // Given
        var wanting = await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/wanting");
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/pending", connected: false);
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/other", eventTypes: WebhookEventTypes.GroupCancelled);
        var paused = await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/paused");
        await using (var pausing = _database.NewContext())
        {
            (await pausing.Webhooks.SingleAsync(candidate => candidate.Id == paused.Id)).Pause(null);
            await pausing.SaveChangesAsync();
        }

        var (_, groupId) = await PlannedAsync();

        // When
        await FailAsync(groupId);

        // Then
        Assert.AreEqual(wanting.Id, (await DeliveriesAsync()).Single().WebhookId);
    }

    // Why: a group above hears of what its subgroups own only where it said so; otherwise a parent's endpoint would
    // take every team's events.
    [TestMethod]
    public async Task AGroupAbove_HearsOnlyWhereItCoversSubgroups()
    {
        // Given
        var covering = await WebhookAsync(_above, "https://hooks.example.test/covering");
        await WebhookAsync(_above, "https://hooks.example.test/own-only", includeSubgroups: false);
        var (_, groupId) = await PlannedAsync();

        // When
        await FailAsync(groupId);

        // Then
        Assert.AreEqual(covering.Id, (await DeliveriesAsync()).Single().WebhookId);
    }

    // Why: one event goes out under one id to every webhook it reaches, so a receiver taking it from two can tell.
    [TestMethod]
    public async Task OneEvent_SharesItsIdAndBody_AcrossTheWebhooksItReaches()
    {
        // Given
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/a");
        await WebhookAsync(_above, "https://hooks.example.test/b");
        var (_, groupId) = await PlannedAsync();

        // When
        await FailAsync(groupId);

        // Then
        var deliveries = await DeliveriesAsync();
        Assert.HasCount(2, deliveries);
        Assert.HasCount(1, deliveries.Select(delivery => delivery.EventId).Distinct());
        Assert.AreEqual(deliveries[0].Body, deliveries[1].Body);
    }

    // Why: the trigger is retried until it is marked done, so a publish that ran and committed may run again.
    [TestMethod]
    public async Task PublishingTheSameEventsTwice_OwesNothingTheSecondTime()
    {
        // Given
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/a");
        var (_, groupId) = await PlannedAsync();
        await using (var writing = _database.NewContext())
        {
            FailAtNextStep(await GroupAsync(writing, groupId), "boom");
            await writing.SaveChangesAsync();
        }

        await using var context = _database.NewContext();
        var request = JsonSerializer.Deserialize<PublishWebhookEventsRequest>((await context.WorkflowTriggers
            .SingleAsync(trigger => trigger.WorkflowType == PlatformWorkflows.PublishWebhookEvents)).Payload, WorkflowTrigger.ArgumentJson)!;

        // When
        var first = await Handler(context).Handle(new PublishWebhookEventsCommand(request.Events), CancellationToken.None);
        await context.SaveChangesAsync();
        var second = await Handler(context).Handle(new PublishWebhookEventsCommand(request.Events), CancellationToken.None);
        await context.SaveChangesAsync();

        // Then
        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second);
    }

    // Why: a group starting is progress and writes no audit entry; publishing only what the trail holds would never
    // send workflow.group.started.
    [TestMethod]
    public async Task AGroupStarting_IsPublished_ThoughItWritesNoEntry()
    {
        // Given
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/a", eventTypes: WebhookEventTypes.GroupStarted);

        // When
        await PlannedAsync();

        // Then
        Assert.AreEqual(WebhookEventTypes.GroupStarted, (await DeliveriesAsync()).Single().EventType);
    }

    // Why: the commit keeps one trigger per workflow, partition and argument; a subject's events travel together, in
    // the order they were raised, so they are owed — and sent — in that order.
    [TestMethod]
    public async Task OneCommitsEventsForASubject_TravelInOneTrigger_InOrder()
    {
        // When
        var (provision, group) = SlotLevelReached();
        FailAtNextStep(group, "boom");
        await using (var writing = _database.NewContext())
        {
            writing.Workflows.Add(provision);
            writing.GroupExecutions.Add(group);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var trigger = await reading.WorkflowTriggers.SingleAsync(candidate =>
            candidate.WorkflowType == PlatformWorkflows.PublishWebhookEvents
            && candidate.PartitionKey == $"webhooks:{AutomationEntityTypes.GroupExecution}:{group.Id}");
        var events = JsonSerializer.Deserialize<PublishWebhookEventsRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson)!.Events;
        Assert.AreSequenceEqual(
            [WebhookEventTypes.GroupStarted, WebhookEventTypes.GroupFailed],
            [.. events.Select(owed => owed.Cue.Type)]);
        Assert.IsNull(events[0].AuditEntryId);
        Assert.IsNotNull(events[1].AuditEntryId);
    }

    // Why: an installation's credentials go back to unknown on every start and pass again; a recovery published for
    // each would bury the one that follows a real failure.
    [TestMethod]
    public async Task ACheckPassing_IsARecovery_OnlyAfterItFailed()
    {
        // Given
        await WebhookAsync(
            _scenario.OwnerId, "https://hooks.example.test/a", eventTypes: [WebhookEventTypes.CheckFailed, WebhookEventTypes.CheckRecovered]);
        var targetId = _scenario.ExecutionTarget.Id;

        Task RecordAsync(VerificationStatus status) =>
            CommitAndPublishAsync(async context =>
                (await context.ExecutionTargets.SingleAsync(target => target.Id == targetId))
                    .RecordVerification(status, status == VerificationStatus.Reachable ? null : "no route to host", DateTimeOffset.UtcNow));

        // When
        await RecordAsync(VerificationStatus.Reachable);
        await RecordAsync(VerificationStatus.Unreachable);
        await RecordAsync(VerificationStatus.Reachable);

        // Then
        Assert.AreSequenceEqual(
            [WebhookEventTypes.CheckFailed, WebhookEventTypes.CheckRecovered],
            [.. (await DeliveriesAsync()).OrderBy(delivery => delivery.CreatedAt).Select(delivery => delivery.EventType)]);
    }

    // Why: an installation with no webhooks must not fail every commit's publishing because it never said where its
    // Portal is; one with a webhook owed an event must say why nothing went.
    [TestMethod]
    public async Task WithNoPortalOrigin_NothingFails_UntilAWebhookIsOwedSomething()
    {
        // Given
        var (_, groupId) = await PlannedAsync(WebhookSourceConfiguration.Unset);
        var targetId = _scenario.ExecutionTarget.Id;

        // When
        var published = await CommitAndPublishAsync(
            async context => FailAtNextStep(await GroupAsync(context, groupId), "boom"),
            WebhookSourceConfiguration.Unset);
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/a", eventTypes: WebhookEventTypes.CheckFailed);

        // Then
        Assert.AreEqual(0, published);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            CommitAndPublishAsync(
                async context => (await context.ExecutionTargets.SingleAsync(target => target.Id == targetId))
                    .RecordVerification(VerificationStatus.Unreachable, "no route to host", DateTimeOffset.UtcNow),
                WebhookSourceConfiguration.Unset));
    }

    // ── A release going into an environment ──

    // Why: promotion-time policy asks people to agree at the entry gate's policy step, before any plan exists. A receiver
    // that hears of an instance's approvals and never of a release's would leave a release waiting on people nobody
    // told. The gate is in no slot, and says which environment the release goes into.
    [TestMethod]
    [DataRow(WebhookEventTypes.GroupAwaitingApproval)]
    [DataRow(WebhookEventTypes.GroupApproved)]
    [DataRow(WebhookEventTypes.GroupRejected)]
    public async Task AnEntryGatesApprovals_ArePublished_WithTheEnvironment_AndNoSlot(string eventType)
    {
        // Given
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/a", eventTypes: eventType);
        var approverId = await DeliveryScenario.SeedApproverAsync(_database.Context, _scenario.OwnerId);
        var (workflowId, entry) = await EntryAwaitingApprovalAsync();

        // When
        if (eventType == WebhookEventTypes.GroupApproved)
        {
            await CommitAndPublishAsync(async context => (await GroupAsync(context, entry.Id)).Approve(
                InstanceWorkflow.Keys.Policy, PromotionReview, approverId, null, OwnerStanding.OwningGroup, _scenario.ActorId));
        }
        else if (eventType == WebhookEventTypes.GroupRejected)
        {
            await CommitAndPublishAsync(async context => (await GroupAsync(context, entry.Id)).Reject(
                InstanceWorkflow.Keys.Policy, PromotionReview, approverId, OwnerStanding.OwningGroup, _scenario.ActorId,
                "Not this week."));
        }

        // Then
        var delivery = (await DeliveriesAsync()).Single();
        var data = JsonNode.Parse(delivery.Body)!.AsObject()["data"]!.AsObject();
        Assert.AreEqual(eventType, delivery.EventType);
        Assert.AreEqual(entry.Id, (Guid)data["groupExecutionId"]!);
        Assert.AreEqual(entry.GroupKey, (string)data["group"]!);
        Assert.AreEqual(nameof(WorkflowType.Release), (string)data["workflowType"]!);
        Assert.IsTrue(data.ContainsKey("slot"));
        Assert.IsNull(data["slot"]);
        Assert.AreEqual(DeliveryEntityTypes.Environment, (string)data["environment"]!["type"]!);
        Assert.AreEqual(_scenario.Environment.Id, (Guid)data["environment"]!["id"]!);
        Assert.AreEqual(_scenario.Environment.Name.ToString(), (string)data["environment"]!["name"]!);
        Assert.AreEqual(_scenario.Resource.Id, (Guid)data["subject"]!["id"]!);
        Assert.AreEqual(_scenario.OwnerId, (Guid)data["owner"]!["id"]!);
        Assert.AreEqual(
            $"https://portal.example.test/go?type=resource&id={_scenario.Resource.Id}&workflow={workflowId}",
            (string)data["link"]!);

        if (eventType == WebhookEventTypes.GroupAwaitingApproval)
            Assert.AreEqual(1, (int)data["approvalsAsked"]!);
        else if (eventType == WebhookEventTypes.GroupApproved)
            Assert.AreEqual(1, (int)data["approvals"]!);
        else
            Assert.AreEqual("Not this week.", (string)data["reason"]!);
    }

    // Why: a release stopped at an environment's entry gate deploys nothing there and goes no further. A team whose
    // systems hear only of placements would never learn that the release stopped. Its start is not published: what it
    // deploys there is each placement's own group.
    [TestMethod]
    public async Task AnEntryGateFailing_IsPublishedAsAGroupFailing_WithNoSlot_ButNotItsStart()
    {
        // Given
        await WebhookAsync(
            _scenario.OwnerId, "https://hooks.example.test/a",
            eventTypes: [WebhookEventTypes.GroupStarted, WebhookEventTypes.GroupFailed]);
        var (release, entry) = EntryReached();

        // When
        var published = await CommitAndPublishAsync(context =>
        {
            entry.FailStep(InstanceWorkflow.Keys.Policy, "Blocked by policy: promotion-review.", null);
            entry.Cancel("Not reached: a step before it did not pass.", null);
            context.Workflows.Add(release);
            context.GroupExecutions.Add(entry);
            return Task.CompletedTask;
        });

        // Then
        Assert.AreEqual(StepStatus.Failed, entry.Status);
        Assert.AreEqual(1, published);
        var delivery = (await DeliveriesAsync()).Single();
        var data = JsonNode.Parse(delivery.Body)!.AsObject()["data"]!.AsObject();
        Assert.AreEqual(WebhookEventTypes.GroupFailed, delivery.EventType);
        Assert.AreEqual(entry.Id, (Guid)data["groupExecutionId"]!);
        Assert.IsTrue(data.ContainsKey("slot"));
        Assert.IsNull(data["slot"]);
        Assert.AreEqual("Blocked by policy: promotion-review.", (string)data["reason"]!);
    }

    // ── Narrowing ──

    // Why: a webhook narrowed to an environment or a resource must hear of nothing else, or narrowing is decoration;
    // one narrowed to what the group is about must still hear of it.
    [TestMethod]
    public async Task AGroup_ReachesOnlyTheWebhooksWhoseNarrowingItMatches()
    {
        // Given
        var resource = EntityRef.To(CatalogEntityTypes.Resource, _scenario.Resource.Id);
        var inIt = await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/in", environmentIds: [_scenario.Environment.Id]);
        var aboutIt = await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/about", subjectIds: [resource]);
        await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/elsewhere", environmentIds: [Guid.CreateVersion7()]);
        await WebhookAsync(
            _scenario.OwnerId, "https://hooks.example.test/other",
            subjectIds: [EntityRef.To(CatalogEntityTypes.Component, _scenario.Component.Id)]);
        var (_, groupId) = await PlannedAsync();

        // When
        await FailAsync(groupId);

        // Then
        Assert.AreSequenceEqual(
            [.. new[] { inIt.Id, aboutIt.Id }.Order()],
            [.. (await DeliveriesAsync()).Select(delivery => delivery.WebhookId).Order()]);
    }

    // Why: an environment's level acts on no component or resource; sent to a webhook narrowed to components, it would
    // tell that receiver of every environment its group owns.
    [TestMethod]
    public async Task AnEnvironmentsLevel_DoesNotReachAWebhookNarrowedToSubjects()
    {
        // Given
        var everything = await WebhookAsync(_scenario.OwnerId, "https://hooks.example.test/everything");
        await WebhookAsync(
            _scenario.OwnerId, "https://hooks.example.test/payments",
            subjectIds: [EntityRef.To(CatalogEntityTypes.Component, _scenario.Component.Id)]);
        var (provision, group) = SlotLevelReached();
        await CommitAndPublishAsync(context =>
        {
            context.Workflows.Add(provision);
            context.GroupExecutions.Add(group);
            return Task.CompletedTask;
        });

        // When
        await FailAsync(group.Id);

        // Then
        Assert.AreEqual(everything.Id, (await DeliveriesAsync()).Single().WebhookId);
    }

    // Why: a check has no environment or subject; narrowing it would silently stop every check reaching the webhook.
    [TestMethod]
    public async Task ACheck_ReachesANarrowedWebhook()
    {
        // Given
        await WebhookAsync(
            _scenario.OwnerId, "https://hooks.example.test/a", environmentIds: [_scenario.Environment.Id],
            subjectIds: [EntityRef.To(CatalogEntityTypes.Component, _scenario.Component.Id)],
            eventTypes: WebhookEventTypes.CheckFailed);
        var targetId = _scenario.ExecutionTarget.Id;

        // When
        await CommitAndPublishAsync(async context =>
            (await context.ExecutionTargets.SingleAsync(target => target.Id == targetId))
                .RecordVerification(VerificationStatus.Unreachable, "no route to host", DateTimeOffset.UtcNow));

        // Then
        Assert.AreEqual(WebhookEventTypes.CheckFailed, (await DeliveriesAsync()).Single().EventType);
    }
}
