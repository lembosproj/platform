using System.Text.Json;
using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Organization.Notifications;

/// <summary>
/// Puts what the events behind <paramref name="AuditEntryIds"/> tell people into the inboxes of the people they
/// concern, in the order given (ADR019). It returns how many inbox entries changed.
/// </summary>
/// <remarks>
/// The trigger below sends it, acting as the platform, for the notifying events of each commit. It takes audit entries
/// and not events, so it can only deliver what the audit trail recorded. No field of the API sends it: a caller outside
/// the platform has no audit entry ids to give. When the trigger retries, nothing that was already delivered changes.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationNotificationsDeliver)]
internal sealed record DeliverNotificationsCommand(IReadOnlyList<Guid> AuditEntryIds)
    : ICommand<DeliverNotificationsCommand, int>;

/// <summary>
/// Hands a subject's notifying events to <see cref="DeliverNotificationsCommand"/>, in the Orchestrator.
/// </summary>
/// <remarks>
/// A trigger and not work in the command that raised the event, for the same reason that a release's progress is a
/// trigger. The delivery is written with the event, it is retried until it succeeds, and it is ordered per subject. A
/// command never fails because somebody could not be told. The Orchestrator handles it and not a worker, because this
/// service reads its own state.
/// </remarks>
internal sealed class NotifyTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.Notify;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        acting.TurnOn();

        await mediator.Send(new DeliverNotificationsCommand(((NotifyRequest)argument).AuditEntryIds), cancellationToken);
    }
}

internal sealed class DeliverNotificationsCommandHandler(
    INotificationRepository notifications,
    IAuditLogRepository trail,
    INotificationAudienceResolver audience,
    INotificationDestinationRepository destinations,
    INotificationDeliveryRepository deliveries,
    INotificationChannelResolver channels,
    IGroupReader groups,
    IGroupExecutionReader executions,
    IWorkflowReader workflows,
    IComponentReader components,
    IResourceReader resources,
    IEnvironmentInstanceReader instances,
    IEnvironmentReader environments,
    IExecutionTargetReader targets,
    ICredentialRepository credentials,
    IBlueprintReader blueprints)
    : IRequestHandler<DeliverNotificationsCommand, ValueTask<int>>
{
    /// <summary>
    /// The entries of each scope as this command has them. They are read once and added to as the command raises
    /// entries. So a settle later in the same commit's events finds an entry raised earlier, which the database does
    /// not hold yet.
    /// </summary>
    private readonly Dictionary<string, List<Notification>> _scopes = new(StringComparer.Ordinal);

    private int _changed;

    public async ValueTask<int> Handle(DeliverNotificationsCommand request, CancellationToken cancellationToken)
    {
        var entries = (await trail.GetByIdsAsync(request.AuditEntryIds, cancellationToken)).ToDictionary(entry => entry.Id);

        foreach (var id in request.AuditEntryIds)
        {
            if (!entries.TryGetValue(id, out var notified) || Read(notified) is not { } domainEvent)
                continue;

            foreach (var cue in NotificationMap.For(domainEvent))
            {
                if (cue.Topic is { } topic)
                    await RaiseAsync(topic, cue.Scope, domainEvent, notified, cancellationToken);
                else
                    await SettleAsync(cue, notified, cancellationToken);
            }
        }

        return _changed;
    }

    /// <summary>The event an audit entry recorded, or null when it holds no event that this method can read.</summary>
    private static IDomainEvent? Read(AuditLog entry) =>
        entry is { PayloadType: { } typeName, Payload: { } payload }
        && typeof(IDomainEvent).Assembly.GetType(typeName) is { } type
            ? JsonSerializer.Deserialize(payload, type, AuditLog.PayloadJson) as IDomainEvent
            : null;

    // ── Raising ──

    private async Task RaiseAsync(
        NotificationTopic topic,
        string scope,
        IDomainEvent domainEvent,
        AuditLog notified,
        CancellationToken ct)
    {
        if (await AddressAsync(topic, domainEvent, ct) is not { } addressed)
            return;

        var entries = await EntriesAsync(scope, ct);
        var summary = domainEvent.Describe();
        var inboxes = new List<Notification>();

        foreach (var recipient in addressed.Recipients)
        {
            if (entries.FirstOrDefault(entry => entry.RecipientId == recipient) is { } existing)
            {
                if (existing.AuditEntryId == notified.Id)
                    continue;

                existing.Reraise(addressed.Title, summary, addressed.Opens, notified.Id, notified.Timestamp);
                inboxes.Add(existing);
            }
            else
            {
                var raised = Notification.Raise(
                    recipient, topic, scope, addressed.Title, summary, addressed.Opens, notified.Id,
                    notified.Timestamp);
                notifications.Add(raised);
                entries.Add(raised);
                inboxes.Add(raised);
            }

            _changed++;
        }

        await OweDeliveriesAsync(topic, scope, addressed, summary, inboxes, notified, ct);
    }

    /// <summary>
    /// Owes a delivery of what was raised to every connected destination that wants its topic. These are each
    /// recipient's own destinations, and those of the owning group and of its ancestors that cover subgroups. Each
    /// destination gets one delivery, whoever the recipients were (ADR019).
    /// </summary>
    private async Task OweDeliveriesAsync(
        NotificationTopic topic,
        string scope,
        Addressed addressed,
        string summary,
        IReadOnlyList<Notification> inboxes,
        AuditLog notified,
        CancellationToken ct)
    {
        var owed = (await deliveries.GetDestinationsOwedAsync(notified.Id, ct)).ToHashSet();

        if (inboxes.Count > 0)
        {
            var byRecipient = inboxes.ToDictionary(entry => entry.RecipientId);
            var own = (await destinations.GetForOwnersAsync(DestinationOwner.Person, byRecipient.Keys, ct)).ToList();

            // Somebody who never chose has email on for what waits on their decision: their own is made, as the
            // platform, the first time one of those is owed — and a second made at the same moment for another subject
            // is refused by the index, so the trigger retries and finds this one.
            if (channels.Offered.Contains(NotificationChannel.Email) && NotificationDestination.DefaultPersonalTopics.Contains(topic))
            {
                var chosen = own
                    .Where(destination => destination.Address is AccountEmailAddress)
                    .Select(destination => destination.OwnerId)
                    .ToHashSet();

                foreach (var recipient in byRecipient.Keys.Where(recipient => !chosen.Contains(recipient)))
                {
                    var made = NotificationDestination.PersonalEmail(
                        recipient, NotificationDestination.DefaultPersonalTopics, createdById: null);
                    destinations.Add(made);
                    own.Add(made);
                }
            }

            foreach (var destination in own)
            {
                if (Offered(destination) && destination.Wants(topic) && owed.Add(destination.Id))
                {
                    deliveries.Add(new NotificationDelivery(
                        destination.Id, notified.Id, byRecipient[destination.OwnerId].Id, topic, addressed.Title, summary,
                        addressed.Opens, notified.Timestamp, scope));
                }
            }
        }

        var chain = await groups.GetAncestorIdsAsync(addressed.OwnerId, ct);

        foreach (var destination in await destinations.GetForOwnersAsync(DestinationOwner.Group, chain, ct))
        {
            var covers = destination.OwnerId == addressed.OwnerId || destination.IncludeSubgroups;

            if (covers && Offered(destination) && destination.Wants(topic) && owed.Add(destination.Id))
            {
                deliveries.Add(new NotificationDelivery(
                    destination.Id, notified.Id, notificationId: null, topic, addressed.Title, summary, addressed.Opens,
                    notified.Timestamp, scope));
            }
        }
    }

    // A channel the platform stopped offering — its relay taken away — keeps its destinations for when it comes back,
    // and owes them nothing meanwhile: a delivery nothing can send is a failure for somebody to read about.
    private bool Offered(NotificationDestination destination) => channels.Offered.Contains(destination.Channel);

    /// <summary>
    /// What a raised topic says, the page it opens, the people it goes to, and the group that owns what it is about.
    /// </summary>
    private sealed record Addressed(string Title, NotificationPage Opens, IReadOnlyCollection<Guid> Recipients, Guid OwnerId);

    private async Task<Addressed?> AddressAsync(NotificationTopic topic, IDomainEvent domainEvent, CancellationToken ct) =>
        domainEvent switch
        {
            ApprovalAskedDomainEvent asked => await AddressGroupAsync(topic, asked.EntityId, asked.StepKey, ct),
            GroupExecutionFailedDomainEvent failed => await AddressGroupAsync(topic, failed.EntityId, failed.StepKey, ct),
            ExecutionTargetVerificationChangedDomainEvent target =>
                await AddressTargetAsync(target.EntityId, await CheckWorkflowAsync(target.CheckId, ct), ct),
            CredentialVerificationChangedDomainEvent credential =>
                await AddressCredentialAsync(credential.EntityId, await CheckWorkflowAsync(credential.CheckId, ct), ct),
            BlueprintVersionAvailabilityChangedDomainEvent availability =>
                await AddressBlueprintAsync(
                    availability.EntityId, availability.VersionTag, await CheckWorkflowAsync(availability.CheckId, ct), ct),
            WorkloadInstanceDrainOverdueDomainEvent overdue => await AddressOverdueAsync(overdue, ct),
            WorkloadInstanceDriftDetectedDomainEvent drifted => await AddressDriftAsync(drifted, ct),
            DestinationAwaitsDependencyDomainEvent waits =>
                await AddressGroupAsync(topic, waits.EntityId, waits.StepKey, ct, waits.DependencyName),
            _ => null
        };

    /// <summary>
    /// A placement that is still deployed after its slot's drain deadline. The entry opens on its component's or
    /// resource's page and goes to the nearest people who can tear it down.
    /// </summary>
    private async Task<Addressed?> AddressOverdueAsync(WorkloadInstanceDrainOverdueDomainEvent overdue, CancellationToken ct)
    {
        var environment = (await environments.GetAsync(overdue.EnvironmentId, ct))?.Name.ToString() ?? "an environment";

        (Guid? OwnerId, string? Name, string Type) subject = overdue.SubjectType switch
        {
            CatalogEntityTypes.Component when await components.GetAsync(overdue.SubjectId, ct) is { } component =>
                (component.OwnerId, component.Name.ToString(), "component"),
            CatalogEntityTypes.Resource when await resources.GetAsync(overdue.SubjectId, ct) is { } resource =>
                (resource.OwnerId, resource.Name.ToString(), "resource"),
            _ => (null, null, string.Empty)
        };

        if (subject is not { OwnerId: { } ownerId, Name: { } name })
            return null;

        return new Addressed(
            $"{name} has to leave {environment} · {overdue.SlotName}: its drain was due on {overdue.Deadline:yyyy-MM-dd}",
            new NotificationPage(subject.Type, overdue.SubjectId, name, overdue.SlotName),
            await NearestHoldingAsync(ownerId, PermissionNames.AutomationWorkflowsWrite, ct),
            ownerId);
    }

    /// <summary>
    /// Drift found at a placement. The entry opens the drift check that found it, on its component's or resource's
    /// page. It goes to the nearest people who can deploy there and so put the placement back.
    /// </summary>
    private async Task<Addressed?> AddressDriftAsync(WorkloadInstanceDriftDetectedDomainEvent drifted, CancellationToken ct)
    {
        if (await executions.GetAsync(drifted.CheckId, ct) is not { } check
            || await workflows.GetAsync(check.WorkflowId, ct) is not { } workflow)
        {
            return null;
        }

        var environment = (await environments.GetAsync(drifted.EnvironmentId, ct))?.Name.ToString() ?? "an environment";

        (Guid? OwnerId, string? Name, string Type) subject = workflow.Subject.Type switch
        {
            CatalogEntityTypes.Component when await components.GetAsync(workflow.Subject.Id, ct) is { } component =>
                (component.OwnerId, component.Name.ToString(), "component"),
            CatalogEntityTypes.Resource when await resources.GetAsync(workflow.Subject.Id, ct) is { } resource =>
                (resource.OwnerId, resource.Name.ToString(), "resource"),
            _ => (null, null, string.Empty)
        };

        if (subject is not { OwnerId: { } ownerId, Name: { } name })
            return null;

        var changed = drifted.Count == 1 ? "1 resource" : $"{drifted.Count} resources";

        return new Addressed(
            $"{name} drifted in {environment} · {drifted.SlotName}: {changed} changed outside Lembos",
            new NotificationPage(subject.Type, workflow.Subject.Id, name, drifted.SlotName, WorkflowId: workflow.Id),
            await NearestHoldingAsync(ownerId, PermissionNames.AutomationWorkflowsWrite, ct),
            ownerId);
    }

    /// <summary>
    /// An instance step group's approval or failure. The entry opens the workflow on the page of what the workflow is
    /// about. An approval goes to the nearest people who could give it. A failure goes to whoever asked for the work
    /// and to the nearest approvers. A release's destination step group is addressed by
    /// <see cref="AddressDestinationAsync"/>.
    /// </summary>
    /// <param name="dependencyName">What a destination waits for to be built, when it waits for something.</param>
    private async Task<Addressed?> AddressGroupAsync(
        NotificationTopic topic,
        Guid groupExecutionId,
        string stepKey,
        CancellationToken ct,
        string? dependencyName = null)
    {
        if (await executions.GetAsync(groupExecutionId, ct) is not { } execution
            || await workflows.GetAsync(execution.WorkflowId, ct) is not { } workflow)
        {
            return null;
        }

        if (workflow.FindGroup(execution.GroupKey) is DestinationStepGroup entered)
            return await AddressDestinationAsync(topic, execution, workflow, entered, stepKey, ct, dependencyName);

        if (workflow.FindGroup(execution.GroupKey) is not InstanceStepGroup group)
            return null;

        // A release along a path opens on its own page, with the group's row; other work opens as a workflow.
        var release = workflow is ReleaseWorkflow { WalksPath: true };

        var environment = (await environments.GetAsync(group.EnvironmentRef.Id, ct))?.Name.ToString() ?? "an environment";

        // A foundation names the slot whose targets and values it uses, which is not where it is built.
        var destination = group.Level == InstanceType.Foundation
            ? $"the foundation of {environment}"
            : $"{environment} · {group.SlotName}";

        (Guid? OwnerId, string What, NotificationPage Opens) subject = group.Level switch
        {
            InstanceType.Component when await components.GetAsync(workflow.Subject.Id, ct) is { } component =>
                (component.OwnerId, $"{component.Name} in {destination}",
                    release
                        ? new NotificationPage("component", component.Id, component.Name.ToString(), GroupExecutionId: execution.Id, ReleaseId: workflow.Id)
                        : new NotificationPage("component", component.Id, component.Name.ToString(), WorkflowId: workflow.Id)),
            InstanceType.Resource when await resources.GetAsync(workflow.Subject.Id, ct) is { } resource =>
                (resource.OwnerId, $"{resource.Name} in {destination}",
                    release
                        ? new NotificationPage("resource", resource.Id, resource.Name.ToString(), GroupExecutionId: execution.Id, ReleaseId: workflow.Id)
                        : new NotificationPage("resource", resource.Id, resource.Name.ToString(), WorkflowId: workflow.Id)),
            InstanceType.Foundation or InstanceType.Slot =>
                ((await instances.GetLevelAsync(group.RequireInstance().Id, ct))?.OwnerId, destination,
                    new NotificationPage(
                        "environment", group.EnvironmentRef.Id, environment,
                        group.Level == InstanceType.Slot ? group.SlotName : null, WorkflowId: workflow.Id)),
            _ => (null, destination, new NotificationPage("environment", group.EnvironmentRef.Id, environment, group.SlotName))
        };

        if (subject.OwnerId is not { } ownerId)
            return null;

        var requestedById = workflow.FindAttempt(execution.Attempt)?.CreatedById;

        if (topic == NotificationTopic.PlanApprovalNeeded)
        {
            return await ApprovalAsync(
                $"Approve the plan for {subject.What}", $"Nobody else can approve the plan for {subject.What}", subject.Opens,
                execution, stepKey, ownerId, requestedById, ct);
        }

        return new Addressed(
            $"The work on {subject.What} failed", subject.Opens,
            await WithStarterAsync(
                requestedById, await NearestHoldingAsync(ownerId, PermissionNames.AutomationWorkflowsApprove, ct), ct),
            ownerId);
    }

    /// <summary>
    /// A release's destination. The entry opens the release on its component's or resource's Releases tab. A request
    /// for approval goes to the nearest people who could give it. A failure, or a wait for a dependency, goes to
    /// whoever made the release and to the nearest approvers.
    /// </summary>
    private async Task<Addressed?> AddressDestinationAsync(
        NotificationTopic topic,
        GroupExecution execution,
        Workflow workflow,
        DestinationStepGroup destination,
        string stepKey,
        CancellationToken ct,
        string? dependencyName = null)
    {
        (Guid OwnerId, string Name, string Type)? subject = workflow.Subject.Type switch
        {
            CatalogEntityTypes.Component when await components.GetAsync(workflow.Subject.Id, ct) is { } component =>
                (component.OwnerId, component.Name.ToString(), "component"),
            CatalogEntityTypes.Resource when await resources.GetAsync(workflow.Subject.Id, ct) is { } resource =>
                (resource.OwnerId, resource.Name.ToString(), "resource"),
            _ => null
        };

        if (subject is not { } released)
            return null;

        var environment = (await environments.GetAsync(destination.EnvironmentRef.Id, ct))?.Name.ToString() ?? "an environment";
        var opens = new NotificationPage(released.Type, workflow.Subject.Id, released.Name, ReleaseId: workflow.Id);
        var madeById = workflow.FindAttempt(execution.Attempt)?.CreatedById;

        if (topic == NotificationTopic.ReleaseApprovalNeeded)
        {
            return await ApprovalAsync(
                $"Approve releasing {released.Name} into {environment}",
                $"Nobody else can approve releasing {released.Name} into {environment}", opens,
                execution, stepKey, released.OwnerId, madeById, ct);
        }

        if (topic == NotificationTopic.ReleaseAwaitsDependency)
        {
            return new Addressed(
                $"Releasing {released.Name} into {environment} waits for {dependencyName ?? "something it reads"} to be built",
                opens,
                await WithStarterAsync(
                    madeById, await NearestHoldingAsync(released.OwnerId, PermissionNames.AutomationWorkflowsApprove, ct), ct),
                released.OwnerId);
        }

        return new Addressed(
            destination.Leaves
                ? $"Taking {released.Name} out of {environment} failed"
                : $"Releasing {released.Name} into {environment} failed",
            opens,
            await WithStarterAsync(
                madeById, await NearestHoldingAsync(released.OwnerId, PermissionNames.AutomationWorkflowsApprove, ct), ct),
            released.OwnerId);
    }

    // A failed check opens the check that found it, in its subject's Activity, where what it found and its log are; one
    // no check recorded opens the subject's page.
    private async Task<Addressed?> AddressTargetAsync(Guid targetId, Guid? checkWorkflowId, CancellationToken ct) =>
        await targets.GetAsync(targetId, ct) is { } target
            ? new Addressed(
                $"{target.Name} fails its connection check",
                new NotificationPage("execution-target", target.Id, target.Name.ToString(), WorkflowId: checkWorkflowId),
                await NearestHoldingAsync(target.OwnerId, PermissionNames.InfrastructureExecutionTargetsWrite, ct), target.OwnerId)
            : null;

    private async Task<Addressed?> AddressCredentialAsync(Guid credentialId, Guid? checkWorkflowId, CancellationToken ct) =>
        await credentials.GetAsync(credentialId, ct) is { } credential
            ? new Addressed(
                $"{credential.Name} fails its check",
                new NotificationPage("credential", credential.Id, credential.Name.ToString(), WorkflowId: checkWorkflowId),
                await NearestHoldingAsync(credential.OwnerId, PermissionNames.InfrastructureCredentialsWrite, ct), credential.OwnerId)
            : null;

    private async Task<Addressed?> AddressBlueprintAsync(
        Guid blueprintId, string versionTag, Guid? checkWorkflowId, CancellationToken ct) =>
        await blueprints.GetAsync(blueprintId, ct) is { } blueprint
            ? new Addressed(
                $"{blueprint.Name} {versionTag} cannot be fetched",
                new NotificationPage(
                    "blueprint", blueprint.Id, blueprint.Name.ToString(), Version: versionTag, WorkflowId: checkWorkflowId),
                await NearestHoldingAsync(blueprint.OwnerId, PermissionNames.InfrastructureBlueprintsWrite, ct), blueprint.OwnerId)
            : null;

    /// <summary>The workflow that the check's group execution belongs to, or null when no check recorded it.</summary>
    private async Task<Guid?> CheckWorkflowAsync(Guid? checkId, CancellationToken ct) =>
        checkId is { } id ? (await executions.GetAsync(id, ct))?.WorkflowId : null;

    // ── Who ──

    /// <summary>
    /// An approval that was asked for goes to the nearest people who could give it. When nobody but the person who
    /// asked may give it, that person and the nearest people who own the work are told so instead. Then the approval
    /// does not wait unseen for people who do not exist.
    /// </summary>
    private async Task<Addressed> ApprovalAsync(
        string title,
        string nobodyTitle,
        NotificationPage opens,
        GroupExecution execution,
        string stepKey,
        Guid ownerId,
        Guid? requestedById,
        CancellationToken ct)
    {
        // People holding the approve permission whom some policy still waiting would admit (ADR006).
        var approvers = await NearestAsync(
            ownerId,
            (person, standing) => person.Permissions.Contains(PermissionNames.AutomationWorkflowsApprove, StringComparer.Ordinal)
                                  && execution.CanBeApprovedBy(stepKey, person.UserId, standing, requestedById),
            ct);

        return approvers.Count > 0
            ? new Addressed(title, opens, approvers, ownerId)
            : new Addressed(
                nobodyTitle, opens,
                await WithStarterAsync(requestedById, await NearestHoldingAsync(ownerId, PermissionNames.AutomationWorkflowsWrite, ct), ct),
                ownerId);
    }

    /// <summary>
    /// The people at the nearest level where anyone qualifies. That is the owning group's members, else its parent's
    /// members, and so on up the tree. So a team hears about its own work, and a group above is asked only when nobody
    /// nearer can answer.
    /// </summary>
    /// <param name="qualifies">
    /// Whether a person qualifies, given whether they are in the owning group or in a group above it.
    /// </param>
    private async Task<IReadOnlyCollection<Guid>> NearestAsync(
        Guid ownerId, Func<Addressee, OwnerStanding, bool> qualifies, CancellationToken ct)
    {
        var levels = await audience.GetMembersUpwardAsync(ownerId, ct);

        for (var depth = 0; depth < levels.Count; depth++)
        {
            var standing = depth == 0 ? OwnerStanding.OwningGroup : OwnerStanding.GroupAbove;
            var qualified = levels[depth].Where(person => qualifies(person, standing)).Select(person => person.UserId).ToList();

            if (qualified.Count > 0)
                return qualified;
        }

        return [];
    }

    private Task<IReadOnlyCollection<Guid>> NearestHoldingAsync(Guid ownerId, string permission, CancellationToken ct) =>
        NearestAsync(ownerId, (person, _) => person.Permissions.Contains(permission, StringComparer.Ordinal), ct);

    /// <summary>
    /// The others, and also whoever started the work when that was a person. A machine's request has nobody to tell.
    /// </summary>
    private async Task<IReadOnlyCollection<Guid>> WithStarterAsync(
        Guid? starterId,
        IReadOnlyCollection<Guid> others,
        CancellationToken ct) =>
        starterId is { } id && await audience.GetPersonAsync(id, ct) is { } starter
            ? [starter.UserId, .. others.Where(other => other != starter.UserId)]
            : others;

    // ── Settling ──

    private async Task SettleAsync(NotificationCue cue, AuditLog notified, CancellationToken ct)
    {
        foreach (var entry in await EntriesAsync(cue.Scope, ct))
        {
            if (cue.OnlyFor is { } only && entry.RecipientId != only)
                continue;
            if (entry.IsSettled || entry.AuditEntryId == notified.Id)
                continue;

            entry.Settle(cue.Settlement!, notified.Id, notified.Timestamp);
            _changed++;
        }

        // What was sent about it says so too, and a post that can be edited is. An answer meant for one person — "You
        // approved" — only where it went to them alone: a group's channel, or anybody else's, would read it as theirs.
        var own = cue.OnlyFor is { } person
            ? (await destinations.GetForOwnersAsync(DestinationOwner.Person, [person], ct)).Select(destination => destination.Id).ToHashSet()
            : null;

        foreach (var delivery in await deliveries.GetForScopeAsync(cue.Scope, ct))
        {
            if (own is not null && !own.Contains(delivery.DestinationId))
                continue;
            if (delivery.AuditEntryId != notified.Id)
                delivery.Settle(cue.Settlement!, notified.Timestamp);
        }
    }

    private async Task<List<Notification>> EntriesAsync(string scope, CancellationToken ct)
    {
        if (!_scopes.TryGetValue(scope, out var entries))
        {
            entries = [.. await notifications.GetByScopeAsync(scope, ct)];
            _scopes[scope] = entries;
        }

        return entries;
    }
}
