using System.Text.Json;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Notifications;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Organization;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Lembos.Orchestrator.Infrastructure.Security;
using Lembos.WorkflowTriggers;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Organization;

/// <summary>
/// What a commit's notifying events put in people's inboxes: the nearest people who can act, an answer settling what
/// it answered, and nothing twice (ADR019).
/// </summary>
[TestClass]
public class NotificationDeliveryTests
{
    private OrchestratorDatabase _database = null!;
    private DeliveryScenario _scenario = null!;

    private Guid _requester;
    private Guid _teamApprover;
    private Guid _teamMember;
    private Guid _aboveApprover;
    private Guid _aboveGroup;

    [TestInitialize]
    public async Task Setup()
    {
        _database = new OrchestratorDatabase();
        _scenario = await DeliveryScenario.SeedAsync(_database);
        var context = _database.Context;

        // The team that owns the resource, with a parent above it — whose approver can reach its work too.
        var above = new Group("organisation");
        var approving = TestData.Role("approver", [Permission.AutomationWorkflowsApprove, Permission.AutomationWorkflowsRead]);
        context.Groups.Add(above);
        context.Roles.Add(approving);
        await context.SaveChangesAsync();
        _scenario.Owner.ChangeParent(above.Id, [above.Id], null);
        _aboveGroup = above.Id;

        _requester = _scenario.ActorId;
        _scenario.Actor.Activate(null);
        _scenario.Actor.AssignRole(approving, null);
        _teamApprover = Member(_scenario.Owner, "Grace Hopper", approving);
        _teamMember = Member(_scenario.Owner, "Bob Contributor", role: null);
        _aboveApprover = Member(above, "Root Approver", approving);
        await context.SaveChangesAsync();

        Guid Member(Group group, string name, Domain.Aggregates.Organization.Roles.Role? role)
        {
            var user = new User(name, $"{name.Replace(' ', '.').ToLowerInvariant()}@example.test");
            user.Activate(null);
            if (role is not null)
                user.AssignRole(role, null);
            group.AddMember(user, null);
            context.Users.Add(user);
            return user.Id;
        }
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>
    /// The scenario's resource applied as the requester asked, its group planned and its next step its policy step.
    /// Committed; nobody is asked anything yet.
    /// </summary>
    private Task<(Guid WorkflowId, Guid GroupExecutionId)> PlannedAsync() =>
        ResourceApplies.PlannedAsync(_database, _scenario, _requester);

    /// <summary>
    /// <see cref="PlannedAsync"/>, then its policy step asks one person who may approve: the commit tells people of
    /// it.
    /// </summary>
    private async Task<(Guid WorkflowId, Guid GroupExecutionId)> AwaitingApprovalAsync()
    {
        var planned = await PlannedAsync();
        await CommitAndDeliverAsync(async context => AskApproval(await GroupAsync(context, planned.GroupExecutionId)));
        return planned;
    }

    private static async Task<GroupExecution> GroupAsync(OrchestratorDbContext context, Guid groupId) =>
        (await new GroupExecutionRepository(context).GetAsync(groupId))!;

    /// <summary>Whose members the policy step's one policy asks to agree.</summary>
    private ApproverScope _scope = ApproverScope.OwningGroupAndAbove;

    private void AskApproval(GroupExecution group) =>
        group.AskApprovals(InstanceWorkflow.Keys.Policy, ResourceApplies.AsksOneApprover(_scope), null);

    private void Approve(GroupExecution group) =>
        group.Approve(
            InstanceWorkflow.Keys.Policy, ResourceApplies.FourEyes, _teamApprover, null, OwnerStanding.OwningGroup, _requester);

    /// <summary>Approved, then its apply fails, as the worker reports it: the step after it is never reached.</summary>
    private void ApproveAndFail(GroupExecution group, string error = "the plan could not be applied")
    {
        Approve(group);
        group.StartStep(InstanceWorkflow.Keys.Apply, null);
        group.FailStep(InstanceWorkflow.Keys.Apply, error, null);
        group.MarkStepInactive(InstanceWorkflow.Keys.Outputs, "Not reached: a step before it did not pass.", null);
    }

    /// <summary>Commits <paramref name="change"/>, then delivers what its commit owed, as the trigger would.</summary>
    private async Task<int> CommitAndDeliverAsync(Func<OrchestratorDbContext, Task> change)
    {
        await using (var writing = _database.NewContext())
        {
            await change(writing);
            await writing.SaveChangesAsync();
        }

        await using var context = _database.NewContext();
        var owed = await context.WorkflowTriggers.Where(trigger => trigger.WorkflowType == PlatformWorkflows.Notify).ToListAsync();
        var delivered = 0;

        foreach (var trigger in owed)
        {
            var request = JsonSerializer.Deserialize<NotifyRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson)!;
            delivered += await Handler(context, _emailOffered, _slackOffered)
                .Handle(new DeliverNotificationsCommand(request.AuditEntryIds), CancellationToken.None);
            context.WorkflowTriggers.Remove(trigger);
        }

        await context.SaveChangesAsync();
        return delivered;
    }

    /// <summary>Whether the installation offers email, as a mail relay would make it.</summary>
    private bool _emailOffered = true;

    /// <summary>Whether the installation offers Slack, as a Slack app credential that posts would make it.</summary>
    private bool _slackOffered;

    /// <summary>The installation's credentials as they offer each channel: a relay that notifies, an app that posts.</summary>
    private static CredentialsConfig Offering(bool email, bool slack)
    {
        var credentials = new CredentialsConfig();

        if (email)
        {
            credentials.Installation["mail"] = new InstallationCredentialConfig
            {
                Type = "SmtpRelay",
                Url = "smtp://localhost:1025",
                Security = "None",
                Mail = true,
                Notifications = true
            };
        }

        if (slack)
            credentials.Installation["slack"] = new InstallationCredentialConfig { Type = "SlackApp", Notifications = true };

        return credentials;
    }

    private static DeliverNotificationsCommandHandler Handler(
        OrchestratorDbContext context,
        bool emailOffered = true,
        bool slackOffered = false) =>
        new(new NotificationRepository(context),
            new AuditLogRepository(context),
            new NotificationAudienceResolver(context, new GroupRepository(context)),
            new NotificationDestinationRepository(context),
            new NotificationDeliveryRepository(context),
            new NotificationChannelResolver(Offering(emailOffered, slackOffered)),
            new GroupRepository(context),
            new GroupExecutionRepository(context),
            new WorkflowRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new EnvironmentInstanceRepository(context),
            new EnvironmentRepository(context),
            new ExecutionTargetRepository(context),
            new CredentialRepository(context),
            new BlueprintRepository(context));

    private async Task<List<Notification>> InboxesAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.Notifications.AsNoTracking().ToListAsync();
    }

    // Why: the team owning the work answers its own approvals. The requester may not approve their own work, a member
    // without the permission cannot, and the group above is asked only when nobody nearer can.
    [TestMethod]
    public async Task AnApprovalAskedFor_ReachesTheNearestWhoCanApprove_AndNobodyElse()
    {
        // When
        var (workflowId, groupId) = await AwaitingApprovalAsync();

        // Then
        var entry = (await InboxesAsync()).Single();
        Assert.AreEqual(_teamApprover, entry.RecipientId);
        Assert.AreEqual(NotificationTopic.PlanApprovalNeeded, entry.Topic);
        Assert.AreEqual($"group-execution/{groupId}/approval", entry.Scope);
        Assert.AreEqual(
            new NotificationPage("resource", _scenario.Resource.Id, _scenario.Resource.Name.ToString(), WorkflowId: workflowId),
            entry.Opens);
        Assert.IsFalse(entry.IsRead);
    }

    // Why: a foundation is an environment's level as a slot is, and its plan is approved the same way. Its owner was read
    // as a slot's, which a foundation is not, so its approval reached nobody and the provision waited for people nobody
    // told.
    [TestMethod]
    public async Task AFoundationsApproval_ReachesTheNearestWhoCanApprove_OnTheEnvironmentsPage()
    {
        // Given
        var foundation = new FoundationInstance(
            _scenario.Environment.ToRef(), EnvironmentDesiredState.ForFoundation(_scenario.EnvironmentVersion),
            _scenario.OwnerId, _scenario.ActorId);
        var provision = ProvisionWorkflow.For(
            _scenario.Environment.ToRef(),
            [
                new ProvisionStepGroup(
                    InstanceType.Foundation, foundation.ToRef(), _scenario.Environment.ToRef(), _scenario.SlotName,
                    BlueprintToolType.Terraform, _scenario.BlueprintVersionRef(),
                    EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, _scenario.EnvironmentVersion.Id), specVersionRef: null)
            ],
            _requester);
        var group = new GroupExecution(provision, provision.LatestAttempt!, provision.InstanceStepGroups.Single(), _requester);
        group.CompleteStep(
            InstanceWorkflow.Keys.Resolve,
            new ResolveConfigurationReport(
                _scenario.ExecutionTarget.ToRef(), new TerraformContext(new PlatformState(), $"{_scenario.Environment.Id:N}/foundation", [])),
            null);
        group.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), null);
        group.CompleteStep(InstanceWorkflow.Keys.Plan, new PlanReport(true, 1, 0, 0, "sha256:plan"), null);

        _database.Context.FoundationInstances.Add(foundation);
        _database.Context.Workflows.Add(provision);
        _database.Context.GroupExecutions.Add(group);
        await _database.Context.SaveChangesAsync();

        // When
        await CommitAndDeliverAsync(async context => AskApproval(await GroupAsync(context, group.Id)));

        // Then
        var entry = (await InboxesAsync()).Single();
        Assert.AreEqual(_teamApprover, entry.RecipientId);
        Assert.AreEqual(NotificationTopic.PlanApprovalNeeded, entry.Topic);
        Assert.AreEqual($"Approve the plan for the foundation of {_scenario.Environment.Name}", entry.Title);
        Assert.AreEqual(
            new NotificationPage("environment", _scenario.Environment.Id, _scenario.Environment.Name.ToString(), WorkflowId: provision.Id),
            entry.Opens);
    }

    // Why: nobody in the team holding the permission is exactly when the group above has to hear of it — otherwise
    // the work waits for people nobody told.
    [TestMethod]
    public async Task WithNobodyNearerWhoCanApprove_TheGroupAboveIsAsked()
    {
        // Given
        await using (var writing = _database.NewContext())
        {
            var grace = await writing.Users.Include(user => user.Roles).SingleAsync(user => user.Id == _teamApprover);
            grace.RemoveRole(grace.Roles.Single().Id, null);
            await writing.SaveChangesAsync();
        }

        // When
        await AwaitingApprovalAsync();

        // Then
        Assert.AreEqual(_aboveApprover, (await InboxesAsync()).Single().RecipientId);
    }

    // Why: an approval only the person who asked could give was told to nobody, so the work waited for ever and nobody
    // knew. They hear that nobody else can approve it, so somebody can be given the permission.
    [TestMethod]
    public async Task WithNobodyButTheRequesterWhoCouldApprove_TheRequesterIsToldNobodyElseCan()
    {
        // Given
        await using (var writing = _database.NewContext())
        {
            foreach (var id in new[] { _teamApprover, _aboveApprover })
            {
                var approver = await writing.Users.Include(user => user.Roles).SingleAsync(user => user.Id == id);
                approver.RemoveRole(approver.Roles.Single().Id, null);
            }

            await writing.SaveChangesAsync();
        }

        // When
        await AwaitingApprovalAsync();

        // Then
        var entry = (await InboxesAsync()).Single();
        Assert.AreEqual(_requester, entry.RecipientId);
        Assert.AreEqual(NotificationTopic.PlanApprovalNeeded, entry.Topic);
        StringAssert.StartsWith(entry.Title, "Nobody else can approve the plan for ");
    }

    // Why: a policy that asks only the owning group must not be put to the group above when nobody in the team may give
    // it. Asked, the people above would open an approval they are refused, and the requester would never hear that
    // nobody can give it.
    [TestMethod]
    public async Task AnApprovalOnlyTheOwningGroupMayGive_IsNotPutToTheGroupAbove_AndTheRequesterIsTold()
    {
        // Given
        _scope = ApproverScope.OwningGroup;
        await using (var writing = _database.NewContext())
        {
            var grace = await writing.Users.Include(user => user.Roles).SingleAsync(user => user.Id == _teamApprover);
            grace.RemoveRole(grace.Roles.Single().Id, null);
            await writing.SaveChangesAsync();
        }

        // When
        await AwaitingApprovalAsync();

        // Then
        var entry = (await InboxesAsync()).Single();
        Assert.AreEqual(_requester, entry.RecipientId);
        StringAssert.StartsWith(entry.Title, "Nobody else can approve the plan for ");
    }

    // Why: a policy that asks only the owning group is still put to the team when somebody there may give it.
    [TestMethod]
    public async Task AnApprovalOnlyTheOwningGroupMayGive_ReachesTheTeamsApprover()
    {
        // Given
        _scope = ApproverScope.OwningGroup;

        // When
        await AwaitingApprovalAsync();

        // Then
        Assert.AreEqual(_teamApprover, (await InboxesAsync()).Single().RecipientId);
    }

    // Why: an approval answers the question for everybody it was put to; leaving it open would send the next reader
    // to work that has already gone on.
    [TestMethod]
    public async Task Approving_SettlesTheApprover_AndSaysSo()
    {
        // Given
        var (_, groupId) = await AwaitingApprovalAsync();

        // When
        await CommitAndDeliverAsync(async context => Approve(await GroupAsync(context, groupId)));

        // Then
        var entry = (await InboxesAsync()).Single();
        Assert.AreEqual("You approved", entry.Settlement);
        Assert.IsTrue(entry.IsRead);
    }

    // Why: a failure is news for whoever asked for the work, and for the people who answer for the team's changes.
    [TestMethod]
    public async Task AFailure_ReachesTheRequesterAndTheNearestApprovers()
    {
        // Given
        var (_, groupId) = await AwaitingApprovalAsync();

        // When
        await CommitAndDeliverAsync(async context => ApproveAndFail(await GroupAsync(context, groupId)));

        // Then
        var inboxes = await InboxesAsync();
        var failed = inboxes.Where(entry => entry.Topic == NotificationTopic.InstanceWorkFailed).Select(entry => entry.RecipientId).ToHashSet();
        Assert.IsTrue(failed.SetEquals([_requester, _teamApprover]));
        Assert.AreEqual("You approved", inboxes.Single(entry => entry.Topic == NotificationTopic.PlanApprovalNeeded).Settlement);
        Assert.IsFalse(failed.Contains(_teamMember));
    }

    // Why: a failure's summary is the tool's own words, which can be pages of errors. A delivery kept longer than its
    // column fails the commit that owes it, and the trigger retries that commit without end, so nobody hears anything.
    [TestMethod]
    public async Task ALongFailure_IsCutToWhatItsDeliveriesAndInboxEntriesKeep()
    {
        // Given
        await GroupEmailAsync(_scenario.Owner.Id, "checkout@example.test");
        var (_, groupId) = await AwaitingApprovalAsync();
        var error = string.Join('\n', Enumerable.Repeat("Error: creating EC2 Subnet: InvalidParameterValue", 40));

        // When
        await CommitAndDeliverAsync(async context => ApproveAndFail(await GroupAsync(context, groupId), error));

        // Then
        var deliveries = (await DeliveriesAsync()).Where(delivery => delivery.Topic == NotificationTopic.InstanceWorkFailed).ToList();
        var inboxes = (await InboxesAsync()).Where(entry => entry.Topic == NotificationTopic.InstanceWorkFailed).ToList();
        Assert.IsTrue(deliveries.Any(delivery => delivery.NotificationId is null), "The team's address was owed nothing.");
        Assert.IsNotEmpty(inboxes);

        foreach (var summary in deliveries.Select(delivery => delivery.Summary).Concat(inboxes.Select(entry => entry.Summary)))
        {
            Assert.AreEqual(Notification.SummaryMaxLength, summary.Length);
            Assert.EndsWith("…", summary);
        }
    }

    // Why: the trigger is retried until it is marked done, so a delivery that ran and committed may run again.
    [TestMethod]
    public async Task DeliveringTheSameEntriesTwice_ChangesNothingTheSecondTime()
    {
        // Given
        var (_, groupId) = await PlannedAsync();
        await using (var writing = _database.NewContext())
        {
            AskApproval(await GroupAsync(writing, groupId));
            await writing.SaveChangesAsync();
        }

        await using var context = _database.NewContext();
        var request = JsonSerializer.Deserialize<NotifyRequest>(
            (await context.WorkflowTriggers.SingleAsync(trigger =>
                trigger.WorkflowType == PlatformWorkflows.Notify
                && trigger.PartitionKey == $"notify:{AutomationEntityTypes.GroupExecution}:{groupId}")).Payload, WorkflowTrigger.ArgumentJson)!;

        // When
        var first = await Handler(context).Handle(new DeliverNotificationsCommand(request.AuditEntryIds), CancellationToken.None);
        await context.SaveChangesAsync();
        var second = await Handler(context).Handle(new DeliverNotificationsCommand(request.AuditEntryIds), CancellationToken.None);
        await context.SaveChangesAsync();

        // Then
        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second);
    }

    // Why: the commit keeps one trigger per workflow and partition. Approving records the approval and passes the step
    // in one commit, and both say something — so both have to reach the delivery, in the order they were raised.
    [TestMethod]
    public async Task OneCommitsEventsForASubject_TravelInOneTrigger_InOrder()
    {
        // Given
        var (_, groupId) = await AwaitingApprovalAsync();

        // When
        await using (var writing = _database.NewContext())
        {
            Approve(await GroupAsync(writing, groupId));
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var trigger = await reading.WorkflowTriggers.SingleAsync(candidate =>
            candidate.WorkflowType == PlatformWorkflows.Notify
            && candidate.PartitionKey == $"notify:{AutomationEntityTypes.GroupExecution}:{groupId}");
        var ids = JsonSerializer.Deserialize<NotifyRequest>(trigger.Payload, WorkflowTrigger.ArgumentJson)!.AuditEntryIds;
        var events = await reading.AuditLog.Where(entry => ids.Contains(entry.Id)).ToDictionaryAsync(entry => entry.Id, entry => entry.EventName);
        Assert.AreSequenceEqual(["step-approval-recorded", "step-approved"], [.. ids.Select(id => events[id])]);
    }

    // Why: the home page leads with what still needs the reader. Reading an approval does not answer it, so it still
    // waits on them; a failure read is done with. The figures count the same way.
    [TestMethod]
    public async Task AnApprovalReadButUnanswered_StillNeedsTheReader_AndIsCountedAsWaiting()
    {
        // Given
        await AwaitingApprovalAsync();

        await using (var writing = _database.NewContext())
        {
            (await writing.Notifications.SingleAsync()).MarkRead(DateTimeOffset.UtcNow);
            await writing.SaveChangesAsync();
        }

        // When
        await using var reading = _database.NewContext();
        var store = new NotificationReadStore(reading);

        // Then
        Assert.AreEqual(1, (await store.ListAsync(_teamApprover, null, null, true, new PagingArguments(25))).TotalCount);
        Assert.AreEqual(0, (await store.ListAsync(_teamApprover, null, null, false, new PagingArguments(25))).TotalCount);
        Assert.AreEqual(new InboxSummaryModel(Unread: 0, AwaitingDecision: 1), await store.SummarizeAsync(_teamApprover));
    }

    // Why: the inbox is the caller's own. Another person's id must be as unknown as one that does not exist.
    [TestMethod]
    public async Task MarkingRead_ReachesOnlyTheCallersOwnEntries()
    {
        // Given
        await AwaitingApprovalAsync();
        var graces = (await InboxesAsync()).Single();

        // When
        await using var context = _database.NewContext();
        var someoneElse = await new MarkNotificationsReadCommandHandler(
                new NotificationRepository(context), new TestPrincipal(_teamMember), TimeProvider.System)
            .Handle(new MarkNotificationsReadCommand([graces.Id]), CancellationToken.None);
        var theirs = await new NotificationReadStore(context).ListAsync(_teamMember, null, null, null, new PagingArguments(25));
        var hers = await new NotificationReadStore(context).CountUnreadAsync(_teamApprover);

        // Then
        Assert.AreEqual(0, someoneElse);
        Assert.AreEqual(0, theirs.TotalCount);
        Assert.AreEqual(1, hers);
    }

    // ── Beyond the inbox ──

    private async Task<NotificationDestination> GroupEmailAsync(Guid groupId, string address, bool includeSubgroups = true,
        bool connect = true, params NotificationTopic[] topics)
    {
        var destination = NotificationDestination.ForGroup(
            groupId, new EmailAddress(address),
            topics.Length > 0 ? topics : [NotificationTopic.PlanApprovalNeeded, NotificationTopic.InstanceWorkFailed],
            includeSubgroups, _teamApprover);

        if (connect)
        {
            destination.IssueCode("123456", DateTimeOffset.UtcNow);
            destination.Connect("123456", DateTimeOffset.UtcNow, _teamApprover);
        }

        await using var writing = _database.NewContext();
        writing.NotificationDestinations.Add(destination);
        await writing.SaveChangesAsync();
        return destination;
    }

    private async Task<NotificationDestination> GroupSlackAsync(Guid groupId, string channelId)
    {
        var destination = NotificationDestination.ForGroup(
            groupId, new SlackChannelAddress(channelId, "#checkout"), [NotificationTopic.PlanApprovalNeeded],
            includeSubgroups: true, _teamApprover);
        destination.IssueCode("123456", DateTimeOffset.UtcNow);
        destination.Connect("123456", DateTimeOffset.UtcNow, _teamApprover);

        await using var writing = _database.NewContext();
        writing.NotificationDestinations.Add(destination);
        await writing.SaveChangesAsync();
        return destination;
    }

    // Why: a channel that still asks for an approval after the plan was approved sends somebody else to approve it.
    [TestMethod]
    public async Task AnApprovalPostedInSlack_IsEdited_OnceThePlanIsApproved()
    {
        // Given
        _slackOffered = true;
        var channel = await GroupSlackAsync(_scenario.Owner.Id, "C0CD7UZJ0DV");
        var (_, groupId) = await AwaitingApprovalAsync();

        await using (var writing = _database.NewContext())
        {
            (await writing.NotificationDeliveries.SingleAsync(delivery => delivery.DestinationId == channel.Id))
                .Record(DeliveryStatus.Sent, null, DateTimeOffset.UtcNow, "C0CD7UZJ0DV", "1730390400.000100");
            await writing.SaveChangesAsync();
        }

        // When
        await CommitAndDeliverAsync(async context => Approve(await GroupAsync(context, groupId)));

        // Then
        await using var reading = _database.NewContext();
        var posted = await reading.NotificationDeliveries.SingleAsync(delivery => delivery.DestinationId == channel.Id);
        Assert.AreEqual("Approved", posted.Settlement);
        Assert.AreEqual($"group-execution/{groupId}/approval", posted.Scope);
        Assert.IsTrue(await reading.WorkflowTriggers.AnyAsync(
            trigger => trigger.WorkflowType == PlatformWorkflows.SettleNotificationDelivery));
    }

    // Why: the approver's own message says what their inbox says; the team's channel says the plan was approved, not
    // that the reader approved it.
    [TestMethod]
    public async Task TheApproversOwnSlack_SaysTheyApproved_WhileTheChannelSaysApproved()
    {
        // Given
        _slackOffered = true;
        var channel = await GroupSlackAsync(_scenario.Owner.Id, "C0CD7UZJ0DV");
        var own = NotificationDestination.ForPerson(
            _teamApprover, new SlackMemberAddress("U0CDGU8NH99", "Ada Lovelace"), [NotificationTopic.PlanApprovalNeeded],
            _teamApprover);
        own.IssueCode("123456", DateTimeOffset.UtcNow);
        own.Connect("123456", DateTimeOffset.UtcNow, _teamApprover);
        await using (var writing = _database.NewContext())
        {
            writing.NotificationDestinations.Add(own);
            await writing.SaveChangesAsync();
        }

        var (_, groupId) = await AwaitingApprovalAsync();

        // When
        await CommitAndDeliverAsync(async context => Approve(await GroupAsync(context, groupId)));

        // Then
        await using var reading = _database.NewContext();
        Assert.AreEqual("You approved",
            (await reading.NotificationDeliveries.SingleAsync(delivery => delivery.DestinationId == own.Id)).Settlement);
        Assert.AreEqual("Approved",
            (await reading.NotificationDeliveries.SingleAsync(delivery => delivery.DestinationId == channel.Id)).Settlement);
    }

    // Why: a Slack channel is owed nothing while the installation has no Slack app to post with — its destinations wait.
    [TestMethod]
    public async Task WithSlackNotOffered_ASlackChannelIsOwedNothing()
    {
        // Given
        await GroupSlackAsync(_scenario.Owner.Id, "C0CD7UZJ0DV");

        // When
        await AwaitingApprovalAsync();

        // Then
        Assert.IsTrue((await DeliveriesAsync()).All(delivery => delivery.NotificationId is not null));
    }

    private async Task<List<NotificationDelivery>> DeliveriesAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.NotificationDeliveries.AsNoTracking().ToListAsync();
    }

    private async Task<List<NotificationDestination>> OwnEmailsAsync()
    {
        await using var reading = _database.NewContext();
        return await reading.NotificationDestinations.AsNoTracking()
            .Where(destination => destination.OwnerType == DestinationOwner.Person)
            .ToListAsync();
    }

    // Why: somebody away from the Portal most needs to hear what waits on their decision, and a default nobody turned
    // on is the only way a new approver hears of their first approval.
    [TestMethod]
    public async Task AnApproval_IsEmailedToTheApprover_ByDefault_AndLeadsToTheirInboxEntry()
    {
        // When
        await AwaitingApprovalAsync();

        // Then
        var own = (await OwnEmailsAsync()).Single();
        Assert.AreEqual(_teamApprover, own.OwnerId);
        Assert.IsNull(own.CreatedById);
        var delivery = (await DeliveriesAsync()).Single();
        Assert.AreEqual(own.Id, delivery.DestinationId);
        Assert.AreEqual((await InboxesAsync()).Single().Id, delivery.NotificationId);

        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.WorkflowTriggers.AnyAsync(trigger => trigger.WorkflowType == PlatformWorkflows.DeliverNotification));
    }

    [TestMethod]
    public async Task AFailure_IsNotEmailedToSomebodyWhoNeverChose()
    {
        // Given
        var (_, groupId) = await AwaitingApprovalAsync();

        // When
        await CommitAndDeliverAsync(async context => ApproveAndFail(await GroupAsync(context, groupId)));

        // Then
        var deliveries = await DeliveriesAsync();
        var own = await OwnEmailsAsync();
        Assert.IsTrue(deliveries.All(delivery => own.Single(destination => destination.Id == delivery.DestinationId).OwnerId == _teamApprover));
        Assert.IsTrue(deliveries.All(delivery => delivery.Topic == NotificationTopic.PlanApprovalNeeded));
    }

    // Why: a person who turned email off for approvals has chosen; the default must never come back over that.
    [TestMethod]
    public async Task SomebodyWhoTurnedEmailOff_IsNotEmailed()
    {
        // Given
        await using (var writing = _database.NewContext())
        {
            writing.NotificationDestinations.Add(NotificationDestination.PersonalEmail(_teamApprover, [], _teamApprover));
            await writing.SaveChangesAsync();
        }

        // When
        await AwaitingApprovalAsync();

        // Then
        Assert.IsEmpty(await DeliveriesAsync());
        Assert.HasCount(1, await OwnEmailsAsync());
    }

    // Why: without a relay nothing can be sent, and a delivery owed regardless is a failure for somebody to read about.
    [TestMethod]
    public async Task WithEmailNotOffered_NothingIsOwed()
    {
        // Given
        _emailOffered = false;
        await GroupEmailAsync(_scenario.Owner.Id, "checkout@example.test");

        // When
        await AwaitingApprovalAsync();

        // Then
        Assert.IsEmpty(await DeliveriesAsync());
        Assert.IsEmpty(await OwnEmailsAsync());
    }

    // Why: a team's address is posted to once, whoever the recipients were — and an ancestor's only when it asked for
    // what its subgroups own, or the organisation's channel would hear every team's approvals.
    [TestMethod]
    public async Task AGroupsAddress_IsOwedOnce_AndAnAncestorsOnlyWhenItCoversSubgroups()
    {
        // Given
        var team = await GroupEmailAsync(_scenario.Owner.Id, "checkout@example.test");
        var covering = await GroupEmailAsync(_aboveGroup, "platform@example.test", includeSubgroups: true);
        await GroupEmailAsync(_aboveGroup, "leads@example.test", includeSubgroups: false);

        // When
        await AwaitingApprovalAsync();

        // Then
        var groupDeliveries = (await DeliveriesAsync()).Where(delivery => delivery.NotificationId is null).ToList();
        Assert.IsTrue(groupDeliveries.Select(delivery => delivery.DestinationId).ToHashSet().SetEquals([team.Id, covering.Id]));
    }

    // Why: an address nobody has proved, or one its group paused, must receive nothing.
    [TestMethod]
    public async Task AnAddressWaitingForItsCode_OrPaused_IsOwedNothing()
    {
        // Given
        await GroupEmailAsync(_scenario.Owner.Id, "pending@example.test", connect: false);
        var paused = await GroupEmailAsync(_scenario.Owner.Id, "paused@example.test");
        await using (var writing = _database.NewContext())
        {
            (await writing.NotificationDestinations.SingleAsync(destination => destination.Id == paused.Id)).Pause(_teamApprover);
            await writing.SaveChangesAsync();
        }

        // When
        await AwaitingApprovalAsync();

        // Then
        Assert.IsFalse((await DeliveriesAsync()).Any(delivery => delivery.NotificationId is null));
    }

    // Why: somebody archived after a notification was owed to them is no longer the platform's to write to — their
    // address may already belong to somebody else.
    [TestMethod]
    public async Task ADeliveryToSomebodyArchivedSince_IsSkipped_WithNowhereToSendIt()
    {
        // Given
        await AwaitingApprovalAsync();
        var delivery = (await DeliveriesAsync()).Single();
        await using (var writing = _database.NewContext())
        {
            (await writing.Users.SingleAsync(user => user.Id == _teamApprover)).Archive(null);
            await writing.SaveChangesAsync();
        }

        // When
        await using var reading = _database.NewContext();
        var owed = await new NotificationDeliveryReadStore(reading).GetAsync(delivery.Id);

        // Then
        Assert.IsNotNull(owed);
        Assert.AreEqual(new AccountEmailAddressModel(null), owed.To);
        Assert.IsNotNull(owed.SkipReason);
    }

    [TestMethod]
    public async Task ADeliveryToSomebodyActive_GoesToTheirAccountsAddress_AndLeadsToTheirInbox()
    {
        // Given
        await AwaitingApprovalAsync();
        var delivery = (await DeliveriesAsync()).Single();

        // When
        await using var reading = _database.NewContext();
        var owed = await new NotificationDeliveryReadStore(reading).GetAsync(delivery.Id);

        // Then
        Assert.AreEqual(new AccountEmailAddressModel("grace.hopper@example.test"), owed!.To);
        Assert.IsNull(owed.SkipReason);
        Assert.AreEqual($"/notifications?open={delivery.NotificationId}", owed.LinkPath);
        Assert.Contains("plan approvals", owed.SentBecause);
        Assert.AreEqual("Plan approval", owed.Label);
        Assert.AreEqual("Warning", owed.Severity);
    }

    [TestMethod]
    public async Task AGroupsDelivery_LeadsThroughTheRedirect_ToWhereItOpens()
    {
        // Given
        await GroupEmailAsync(_scenario.Owner.Id, "checkout@example.test");
        var (workflowId, _) = await AwaitingApprovalAsync();
        var delivery = (await DeliveriesAsync()).Single(candidate => candidate.NotificationId is null);

        // When
        await using var reading = _database.NewContext();
        var owed = await new NotificationDeliveryReadStore(reading).GetAsync(delivery.Id);

        // Then
        Assert.AreEqual(new EmailAddressModel("checkout@example.test"), owed!.To);
        Assert.AreEqual($"/go?type=resource&id={_scenario.Resource.Id}&workflow={workflowId}", owed.LinkPath);
        Assert.Contains(_scenario.Owner.Name.ToString(), owed.SentBecause);
    }
}
