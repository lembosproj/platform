using System.Text.Json;
using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Webhooks.Events;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Webhooks;

/// <summary>
/// Renders a subject's events into the data that the catalog says they carry. It owes each event to every webhook that
/// wants it, in the order given (ADR020): the owning group's webhooks, and those of the groups above it that cover
/// subgroups. Returns how many deliveries were owed.
/// </summary>
/// <remarks>
/// The trigger below sends this command, as the platform, for each commit's publishing events. Each event goes out
/// under the id that the commit gave it, and every webhook it reaches shares that id. So publishing it again — when the
/// trigger is retried after it committed — owes nothing twice. The Notifier holds the permission as well. That gives it
/// nothing it does not already have: it signs what it sends.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Webhooks.Publish)]
public sealed record PublishWebhookEventsCommand(IReadOnlyList<OwedWebhookEventDto> Events)
    : ICommand<PublishWebhookEventsCommand, int>;

/// <summary>
/// Hands a subject's publishing events to <see cref="PublishWebhookEventsCommand"/>, in the Orchestrator.
/// </summary>
/// <remarks>
/// This is a trigger rather than work in the command that raised the event, for the same reason that notifying is a
/// trigger. What is owed is written with the event, retried until it succeeds, and ordered per subject. And a command
/// never fails because a webhook could not be told. It is handled here rather than in a worker, because this service
/// reads its own state.
/// </remarks>
internal sealed class PublishWebhookEventsTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.PublishWebhookEvents;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        acting.TurnOn();

        await mediator.Send(new PublishWebhookEventsCommand(((PublishWebhookEventsRequest)argument).Events), cancellationToken);
    }
}

internal sealed class PublishWebhookEventsCommandHandler(
    IWebhookRepository webhooks,
    IWebhookDeliveryRepository deliveries,
    IGroupReader groups,
    IAuditLogRepository trail,
    IGroupExecutionReader executions,
    IWorkflowReader workflows,
    IComponentReader components,
    IResourceReader resources,
    IEnvironmentInstanceReader instances,
    IWorkloadInstanceReader placements,
    IEnvironmentReader environments,
    IExecutionTargetReader targets,
    ICredentialRepository credentials,
    IBlueprintReader blueprints,
    WebhookSourceConfiguration source,
    TimeProvider clock) : IRequestHandler<PublishWebhookEventsCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(PublishWebhookEventsCommand request, CancellationToken cancellationToken)
    {
        var owed = 0;

        foreach (var owedEvent in request.Events)
        {
            var cue = owedEvent.Cue;

            if (WebhookEventCatalog.All.FirstOrDefault(definition => definition.Type == cue.Type) is not { IsSubscribable: true } definition
                || await RenderAsync(cue, cancellationToken) is not { } rendering)
            {
                continue;
            }

            var wanting = await WantingAsync(rendering, cue.Type, cancellationToken);

            if (wanting.Count == 0)
                continue;
            if (cue.Type == WebhookEventTypes.CheckRecovered && !await RecoversAsync(owedEvent, cancellationToken))
                continue;

            var eventId = owedEvent.Id.ToString("N");
            var already = (await deliveries.GetWebhooksOwedAsync(eventId, cancellationToken)).ToHashSet();
            var owner = (await groups.GetAsync(rendering.OwnerId, cancellationToken))?.Name ?? "a group";
            var body = WebhookEnvelopeWriter.Write(
                eventId, definition, source.RequireOrigin(), $"{cue.SubjectType}/{cue.SubjectId}", owedEvent.Time,
                rendering.Payload(new WebhookGroupV1(rendering.OwnerId, owner)));
            var at = clock.GetUtcNow();

            foreach (var webhook in wanting.Where(webhook => already.Add(webhook.Id)))
            {
                deliveries.Add(new WebhookDelivery(webhook.Id, eventId, cue.Type, body, cue.SubjectType, cue.SubjectId, at));
                owed++;
            }
        }

        return owed;
    }

    /// <summary>
    /// The webhooks of the owner, and of the groups above it that cover subgroups, that want the event now — its type,
    /// in its environment, about its subjects.
    /// </summary>
    private async Task<IReadOnlyList<Webhook>> WantingAsync(Rendering rendering, string type, CancellationToken ct)
    {
        var chain = await groups.GetAncestorIdsAsync(rendering.OwnerId, ct);

        return
        [
            .. (await webhooks.GetForGroupsAsync(chain, ct))
                .Where(webhook => (webhook.OwnerId == rendering.OwnerId || webhook.IncludeSubgroups)
                                  && webhook.Wants(type, rendering.EnvironmentId, rendering.Subjects))
        ];
    }

    /// <summary>
    /// Whether a check that passes is a recovery: the answer recorded before it, for the same check, was a failure.
    /// </summary>
    /// <remarks>
    /// A check that is asked for again goes back to unknown, and nothing is published for that. So a pass after it —
    /// for every credential the installation declares, on every start — would otherwise be published as a recovery from
    /// nothing. The audit trail holds each answer that changed. Reading the earlier entry through the event map says
    /// what that answer was.
    /// </remarks>
    private async Task<bool> RecoversAsync(OwedWebhookEventDto owedEvent, CancellationToken ct)
    {
        if (owedEvent.AuditEntryId is not { } entryId
            || (await trail.GetByIdsAsync([entryId], ct)).FirstOrDefault() is not { } current)
        {
            return false;
        }

        var reached = false;

        foreach (var entry in await trail.GetLatestAsync(current.EntityId, current.EventName, take: 50, ct))
        {
            if (!reached)
            {
                reached = entry.Id == current.Id;
                continue;
            }

            if (Read(entry) is not { } earlier
                || WebhookEventMap.For(earlier).FirstOrDefault(cue =>
                    cue.Check == owedEvent.Cue.Check && cue.Scope == owedEvent.Cue.Scope) is not { } answer)
            {
                continue;
            }

            return answer.Type == WebhookEventTypes.CheckFailed;
        }

        return false;
    }

    /// <summary>The event an audit entry recorded, or null for one that recorded none this can read.</summary>
    private static IDomainEvent? Read(AuditLog entry) =>
        entry is { PayloadType: { } typeName, Payload: { } payload }
        && typeof(IDomainEvent).Assembly.GetType(typeName) is { } type
            ? JsonSerializer.Deserialize(payload, type, AuditLog.PayloadJson) as IDomainEvent
            : null;

    // ── Rendering ──

    /// <summary>
    /// The group that owns what an event is about, the facts that a webhook's narrowing is checked against, and the
    /// event's data once the owner is named.
    /// </summary>
    /// <param name="EnvironmentId">The environment it happened in; null for a check, or a release abandoned.</param>
    /// <param name="Subjects">
    /// The components and resources it is about; none for a check, or for a group at an environment's own level.
    /// </param>
    private sealed record Rendering(
        Guid OwnerId,
        Guid? EnvironmentId,
        IReadOnlyCollection<EntityRef> Subjects,
        Func<WebhookGroupV1, object> Payload);

    private async Task<Rendering?> RenderAsync(WebhookCue cue, CancellationToken ct) => cue.SubjectType switch
    {
        AutomationEntityTypes.GroupExecution => await GroupAsync(cue, ct),
        DeliveryEntityTypes.WorkloadInstance => await PlacementAsync(cue, ct),
        InfrastructureEntityTypes.ExecutionTarget or InfrastructureEntityTypes.Credential or InfrastructureEntityTypes.Blueprint =>
            await CheckedAsync(cue, ct),
        _ => null
    };

    private async Task<Rendering?> GroupAsync(WebhookCue cue, CancellationToken ct)
    {
        if (await executions.GetAsync(cue.SubjectId, ct) is not { } execution
            || await workflows.GetAsync(execution.WorkflowId, ct) is not { } workflow)
        {
            return null;
        }

        if (workflow.FindGroup(execution.GroupKey) is DestinationStepGroup destination)
            return await EntryAsync(cue, execution, workflow, destination, ct);

        if (workflow.FindGroup(execution.GroupKey) is not InstanceStepGroup group)
            return null;

        var environment = new WebhookEntityV1(
            DeliveryEntityTypes.Environment, group.EnvironmentRef.Id,
            (await environments.GetAsync(group.EnvironmentRef.Id, ct))?.Name.ToString() ?? "an environment");

        (Guid? OwnerId, WebhookEntityV1 Subject, string? Slot) acted = group.Level switch
        {
            InstanceType.Component when await components.GetAsync(workflow.Subject.Id, ct) is { } component =>
                (component.OwnerId, new WebhookEntityV1(CatalogEntityTypes.Component, component.Id, component.Name.ToString()), null),
            InstanceType.Resource when await resources.GetAsync(workflow.Subject.Id, ct) is { } resource =>
                (resource.OwnerId, new WebhookEntityV1(CatalogEntityTypes.Resource, resource.Id, resource.Name.ToString()), null),
            InstanceType.Foundation =>
                ((await instances.GetLevelAsync(group.RequireInstance().Id, ct))?.OwnerId, environment, null),
            InstanceType.Slot =>
                ((await instances.GetLevelAsync(group.RequireInstance().Id, ct))?.OwnerId, environment, group.SlotName),
            _ => (null, environment, group.SlotName)
        };

        if (acted.OwnerId is not { } ownerId)
            return null;

        IReadOnlyCollection<EntityRef> subjects = acted.Subject.Type is CatalogEntityTypes.Component or CatalogEntityTypes.Resource
            ? [EntityRef.To(acted.Subject.Type, acted.Subject.Id)]
            : [];

        var type = workflow.Type.ToString();
        var slot = group.SlotName;

        return new Rendering(ownerId, group.EnvironmentRef.Id, subjects, owner =>
        {
            var link = source.Link(acted.Subject.Type, acted.Subject.Id, acted.Slot, workflow: workflow.Id);

            return cue.Type switch
            {
                WebhookEventTypes.GroupAwaitingApproval => new GroupAwaitingApprovalV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, slot,
                    cue.Count ?? 0, owner, link),
                WebhookEventTypes.GroupApproved => new GroupApprovedV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, slot,
                    cue.Count ?? 0, owner, link),
                WebhookEventTypes.GroupRejected => new GroupRejectedV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, slot,
                    cue.Reason ?? string.Empty, owner, link),
                WebhookEventTypes.GroupStarted => new GroupStartedV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, slot,
                    owner, link),
                WebhookEventTypes.GroupSucceeded => new GroupSucceededV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, slot,
                    owner, link),
                WebhookEventTypes.GroupFailed => new GroupFailedV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, slot,
                    cue.Reason ?? string.Empty, owner, link),
                WebhookEventTypes.GroupCancelled => new GroupCancelledV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, slot,
                    execution.CancellationReason, owner, link),
                _ => throw new InvalidOperationException($"{cue.Type} is not about a workflow group.")
            };
        });
    }

    /// <summary>
    /// A release going into an environment. It is published for the approvals that promotion-time policy asks for, and
    /// for a failure that stops the release there (a block, a quarantined build, a dependency that cannot be read). Its
    /// start and end are not published, because what it deploys there is each placement's own group. It is in no slot
    /// (ADR020).
    /// </summary>
    private async Task<Rendering?> EntryAsync(
        WebhookCue cue, GroupExecution execution, Workflow workflow, DestinationStepGroup destination, CancellationToken ct)
    {
        if (cue.Type is not (WebhookEventTypes.GroupAwaitingApproval or WebhookEventTypes.GroupApproved
            or WebhookEventTypes.GroupRejected or WebhookEventTypes.GroupFailed))
        {
            return null;
        }

        (Guid OwnerId, WebhookEntityV1 Subject)? released = workflow.Subject.Type switch
        {
            CatalogEntityTypes.Component when await components.GetAsync(workflow.Subject.Id, ct) is { } component =>
                (component.OwnerId, new WebhookEntityV1(CatalogEntityTypes.Component, component.Id, component.Name.ToString())),
            CatalogEntityTypes.Resource when await resources.GetAsync(workflow.Subject.Id, ct) is { } resource =>
                (resource.OwnerId, new WebhookEntityV1(CatalogEntityTypes.Resource, resource.Id, resource.Name.ToString())),
            _ => null
        };

        if (released is not { } acted)
            return null;

        var environment = new WebhookEntityV1(
            DeliveryEntityTypes.Environment, destination.EnvironmentRef.Id,
            (await environments.GetAsync(destination.EnvironmentRef.Id, ct))?.Name.ToString() ?? "an environment");
        var type = workflow.Type.ToString();

        return new Rendering(acted.OwnerId, destination.EnvironmentRef.Id, [EntityRef.To(acted.Subject.Type, acted.Subject.Id)], owner =>
        {
            var link = source.Link(acted.Subject.Type, acted.Subject.Id, workflow: workflow.Id);

            return cue.Type switch
            {
                WebhookEventTypes.GroupAwaitingApproval => new GroupAwaitingApprovalV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, null,
                    cue.Count ?? 0, owner, link),
                WebhookEventTypes.GroupApproved => new GroupApprovedV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, null,
                    cue.Count ?? 0, owner, link),
                WebhookEventTypes.GroupFailed => new GroupFailedV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, null,
                    cue.Reason ?? string.Empty, owner, link),
                _ => new GroupRejectedV1(
                    workflow.Id, execution.Attempt, execution.Id, execution.GroupKey, type, acted.Subject, environment, null,
                    cue.Reason ?? string.Empty, owner, link)
            };
        });
    }

    /// <summary>
    /// Drift found at a component's or a resource's placement, linked to the check that found it. Also drift that was
    /// resolved, linked to the component or resource. Webhooks narrow it the same way as a workflow group: it is in an
    /// environment, and it is about its subject.
    /// </summary>
    private async Task<Rendering?> PlacementAsync(WebhookCue cue, CancellationToken ct)
    {
        if (await placements.GetAsync(cue.SubjectId, ct) is not { } placement)
            return null;

        (Guid OwnerId, WebhookEntityV1 Subject)? found = placement.SubjectRef.Type switch
        {
            CatalogEntityTypes.Component when await components.GetAsync(placement.SubjectRef.Id, ct) is { } component =>
                (component.OwnerId, new WebhookEntityV1(CatalogEntityTypes.Component, component.Id, component.Name.ToString())),
            CatalogEntityTypes.Resource when await resources.GetAsync(placement.SubjectRef.Id, ct) is { } resource =>
                (resource.OwnerId, new WebhookEntityV1(CatalogEntityTypes.Resource, resource.Id, resource.Name.ToString())),
            _ => null
        };

        if (found is not { } placed)
            return null;

        var check = cue.CheckId is { } checkId ? await executions.GetAsync(checkId, ct) : null;

        if (cue.Type == WebhookEventTypes.InstanceDrifted && check is null)
            return null;

        var environment = new WebhookEntityV1(
            DeliveryEntityTypes.Environment, placement.EnvironmentRef.Id,
            (await environments.GetAsync(placement.EnvironmentRef.Id, ct))?.Name.ToString() ?? "an environment");

        return new Rendering(placed.OwnerId, placement.EnvironmentRef.Id, [placement.SubjectRef], owner =>
            cue.Type == WebhookEventTypes.InstanceDrifted
                ? new InstanceDriftedV1(
                    placement.Id, placed.Subject, environment, placement.SlotName, cue.Count ?? 0, check!.WorkflowId, owner,
                    source.Link(placed.Subject.Type, placed.Subject.Id, workflow: check.WorkflowId))
                : new InstanceDriftResolvedV1(
                    placement.Id, placed.Subject, environment, placement.SlotName, cue.Status ?? string.Empty, owner,
                    source.Link(placed.Subject.Type, placed.Subject.Id)));
    }

    private async Task<Rendering?> CheckedAsync(WebhookCue cue, CancellationToken ct)
    {
        (Guid OwnerId, string Name)? found = cue.SubjectType switch
        {
            InfrastructureEntityTypes.ExecutionTarget when await targets.GetAsync(cue.SubjectId, ct) is { } target =>
                (target.OwnerId, target.Name.ToString()),
            InfrastructureEntityTypes.Credential when await credentials.GetAsync(cue.SubjectId, ct) is { } credential =>
                (credential.OwnerId, credential.Name.ToString()),
            InfrastructureEntityTypes.Blueprint when await blueprints.GetAsync(cue.SubjectId, ct) is { } blueprint =>
                (blueprint.OwnerId, blueprint.Name.ToString()),
            _ => null
        };

        if (found is not { } subject)
            return null;

        var checkedEntity = new WebhookEntityV1(cue.SubjectType, cue.SubjectId, subject.Name);
        var check = cue.Check ?? string.Empty;

        // The check that found it, in its subject's Activity; a version of a blueprint where no check recorded it.
        var checkWorkflowId = cue.CheckId is { } checkId ? (await executions.GetAsync(checkId, ct))?.WorkflowId : null;

        return new Rendering(subject.OwnerId, null, [], owner =>
        {
            var link = source.Link(
                cue.SubjectType, cue.SubjectId,
                version: cue.SubjectType == InfrastructureEntityTypes.Blueprint ? cue.Scope : null,
                workflow: checkWorkflowId);

            return cue.Type == WebhookEventTypes.CheckFailed
                ? new CheckFailedV1(checkedEntity, check, cue.Scope, cue.Status ?? string.Empty, cue.Reason, owner, link)
                : new CheckRecoveredV1(checkedEntity, check, cue.Scope, owner, link);
        });
    }
}
