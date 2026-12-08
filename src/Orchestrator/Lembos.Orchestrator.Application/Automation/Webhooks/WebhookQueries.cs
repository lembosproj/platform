using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Webhooks.Events;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Webhooks;

// ── Read models ──

/// <summary>An environment, component or resource a webhook is narrowed to, by the name it has now.</summary>
/// <param name="Type"><c>environment</c>, <c>component</c> or <c>resource</c>.</param>
/// <param name="Name">Its qualified name; null when it no longer exists, and then its id never matches again.</param>
public sealed record WebhookNarrowingDto(string Type, Guid Id, string? Name);

/// <summary>A group's webhook (ADR020).</summary>
/// <param name="EventTypes">Each is a type from the event catalog, in the catalog's order.</param>
/// <param name="Environments">
/// The environments its workflow and instance events are narrowed to, by name. None means every environment.
/// </param>
/// <param name="Subjects">
/// The components and resources the events are narrowed to, by name. None means everything its group owns.
/// </param>
/// <param name="Connection">
/// A <c>WebhookConnection</c>: <c>Pending</c> until its endpoint accepts the test event, then <c>Connected</c>.
/// </param>
/// <param name="ConnectionMessage">Why the last test event was not accepted, in words a person can act on.</param>
/// <param name="SigningKeyRotatedAt">When its signing key was made, or last replaced.</param>
/// <param name="PreviousKeyRetiresAt">
/// After a rotation, the time until which the previous key still signs beside the new one; null once it no longer
/// does.
/// </param>
public sealed record WebhookModel(
    Guid Id,
    Guid GroupId,
    string Name,
    string Url,
    IReadOnlyList<string> EventTypes,
    bool IncludeSubgroups,
    IReadOnlyList<WebhookNarrowingDto> Environments,
    IReadOnlyList<WebhookNarrowingDto> Subjects,
    bool IsPaused,
    string Connection,
    DateTimeOffset? ConnectedAt,
    string? ConnectionMessage,
    DateTimeOffset? LastDeliveredAt,
    Guid SigningKeyId,
    DateTimeOffset? SigningKeyRotatedAt,
    DateTimeOffset? PreviousKeyRetiresAt,
    AuditDto Audit);

/// <summary>One event owed to a webhook, as its delivery log shows it.</summary>
/// <param name="Status">A <c>WebhookDeliveryStatus</c>: <c>Pending</c>, <c>Sent</c> or <c>Failed</c>.</param>
/// <param name="SubjectType">
/// What the event is about: <c>group-execution</c>, <c>workload-instance</c>, or the checked entity's type.
/// </param>
/// <param name="LastStatusCode">The HTTP status the endpoint last answered with; null where it never answered.</param>
public sealed record WebhookDeliveryModel(
    Guid Id,
    Guid WebhookId,
    string EventId,
    string EventType,
    string SubjectType,
    Guid SubjectId,
    string Status,
    int Attempts,
    int? LastStatusCode,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt);

/// <summary>
/// A webhook that hears of an environment, a component or a resource, as that entity's page lists it.
/// </summary>
/// <param name="GroupId">
/// The group it belongs to: the entity's owner, or a group above it that covers subgroups.
/// </param>
/// <param name="EventTypes">
/// The types it is sent that can be about the entity: those of workflow groups and instances, in the catalog's order.
/// Checks are never about the entity, so they are left out.
/// </param>
public sealed record EntityWebhookModel(Guid Id, string Name, Guid GroupId, string GroupName, IReadOnlyList<string> EventTypes);

/// <summary>A type a webhook may be sent, as the picker offers it.</summary>
/// <param name="Family">A <c>WebhookEventFamily</c>: <c>Workflows</c>, <c>Checks</c> or <c>Instances</c>.</param>
/// <param name="DataSchema">Where the JSON Schema of its data is published.</param>
public sealed record WebhookEventTypeModel(string Type, string Family, string Description, string DataSchema);

public interface IWebhookReadStore
{
    Task<IReadOnlyList<WebhookModel>> ListForGroupAsync(Guid groupId, CancellationToken ct = default);

    /// <summary>
    /// The webhooks that sign with <paramref name="signingKeyIds"/> — one for each key, because a key is made with its
    /// webhook.
    /// </summary>
    Task<IReadOnlyList<WebhookModel>> ListBySigningKeysAsync(IReadOnlyList<Guid> signingKeyIds, CancellationToken ct = default);

    /// <summary>How many webhooks each group has; a group with none is left out.</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountForGroupsAsync(IReadOnlyList<Guid> groupIds, CancellationToken ct = default);

    Task<WebhookModel?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>A webhook's deliveries owed since <paramref name="since"/>, newest first.</summary>
    Task<PagedResult<WebhookDeliveryModel>> ListDeliveriesAsync(
        Guid webhookId,
        DateTimeOffset since,
        int page,
        int pageSize,
        CancellationToken ct = default);

    /// <summary>The same deliveries, a keyset page at a time (ADR009).</summary>
    Task<Page<WebhookDeliveryModel>> ListDeliveriesPageAsync(
        Guid webhookId,
        DateTimeOffset since,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// What sending a delivery to its webhook's URL as it is now needs; null when it was sent already, or when it or
    /// its webhook no longer exists.
    /// </summary>
    Task<WebhookRequestModel?> GetDeliveryRequestAsync(Guid deliveryId, CancellationToken ct = default);

    /// <summary>Deliveries owed before <paramref name="cutoff"/>, oldest first.</summary>
    Task<IReadOnlyList<Guid>> ListDeliveriesOwedBeforeAsync(DateTimeOffset cutoff, int take, CancellationToken ct = default);
}

/// <summary>A group's webhooks, by name.</summary>
/// <remarks>
/// The people who change the webhooks also read them: whoever reaches the group, which means its members and the
/// members of the groups above it.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListGroupWebhooksQuery(Guid GroupId) : IQuery<ListGroupWebhooksQuery, IReadOnlyList<WebhookModel>>;

internal sealed class ListGroupWebhooksQueryHandler(IWebhookReadStore store, IGroupReader groups, IOwnershipGuard ownership)
    : IRequestHandler<ListGroupWebhooksQuery, ValueTask<IReadOnlyList<WebhookModel>>>
{
    public async ValueTask<IReadOnlyList<WebhookModel>> Handle(ListGroupWebhooksQuery request, CancellationToken cancellationToken)
    {
        var group = await groups.GetAsync(request.GroupId, cancellationToken)
                    ?? throw new NotFoundException("Group", request.GroupId);
        await ownership.EnsureReachesAsync(group.Id, group.Name, cancellationToken);

        return await store.ListForGroupAsync(group.Id, cancellationToken);
    }
}

/// <summary>How many webhooks each group the caller reaches has — the count on a group's Webhooks tab.</summary>
/// <remarks>
/// A group the caller does not reach is left out rather than counted. Reading a group's webhooks takes reach, and
/// reading the group does not. The count of its webhooks is a reading of them.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record CountGroupWebhooksQuery(IReadOnlyList<Guid> GroupIds)
    : IQuery<CountGroupWebhooksQuery, IReadOnlyDictionary<Guid, int>>;

internal sealed class CountGroupWebhooksQueryHandler(IWebhookReadStore store, IOwnershipGuard ownership)
    : IRequestHandler<CountGroupWebhooksQuery, ValueTask<IReadOnlyDictionary<Guid, int>>>
{
    public async ValueTask<IReadOnlyDictionary<Guid, int>> Handle(
        CountGroupWebhooksQuery request,
        CancellationToken cancellationToken)
    {
        var reached = new List<Guid>();

        foreach (var groupId in request.GroupIds.Distinct())
        {
            if (await ownership.ReachesAsync(groupId, cancellationToken))
                reached.Add(groupId);
        }

        if (reached.Count == 0)
            return new Dictionary<Guid, int>();

        var counts = await store.CountForGroupsAsync(reached, cancellationToken);
        return reached.ToDictionary(groupId => groupId, groupId => counts.GetValueOrDefault(groupId));
    }
}

/// <summary>
/// The webhook each signing key signs for. A credential page uses it to link back to the webhook, and to rotating the
/// key.
/// </summary>
/// <remarks>A webhook is left out where the caller does not reach its group, the same as in the group's list.</remarks>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record GetWebhooksBySigningKeyQuery(IReadOnlyList<Guid> SigningKeyIds)
    : IQuery<GetWebhooksBySigningKeyQuery, IReadOnlyDictionary<Guid, WebhookModel>>;

internal sealed class GetWebhooksBySigningKeyQueryHandler(IWebhookReadStore store, IOwnershipGuard ownership)
    : IRequestHandler<GetWebhooksBySigningKeyQuery, ValueTask<IReadOnlyDictionary<Guid, WebhookModel>>>
{
    public async ValueTask<IReadOnlyDictionary<Guid, WebhookModel>> Handle(
        GetWebhooksBySigningKeyQuery request,
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, WebhookModel>();

        foreach (var webhook in await store.ListBySigningKeysAsync(request.SigningKeyIds, cancellationToken))
        {
            if (await ownership.ReachesAsync(webhook.GroupId, cancellationToken))
                found[webhook.SigningKeyId] = webhook;
        }

        return found;
    }
}

/// <summary>One webhook, or null when there is none.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record GetWebhookByIdQuery(Guid Id) : IQuery<GetWebhookByIdQuery, WebhookModel?>;

internal sealed class GetWebhookByIdQueryHandler(IWebhookReadStore store, IOwnershipGuard ownership)
    : IRequestHandler<GetWebhookByIdQuery, ValueTask<WebhookModel?>>
{
    public async ValueTask<WebhookModel?> Handle(GetWebhookByIdQuery request, CancellationToken cancellationToken)
    {
        if (await store.GetAsync(request.Id, cancellationToken) is not { } webhook)
            return null;

        await ownership.EnsureReachesAsync(webhook.GroupId, webhook.Name, cancellationToken);
        return webhook;
    }
}

/// <summary>What a webhook was owed in the last <see cref="WebhookDelivery.KeptFor"/>, newest first.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListWebhookDeliveriesQuery(
    Guid WebhookId,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize) : IQuery<ListWebhookDeliveriesQuery, PagedResult<WebhookDeliveryModel>>;

internal sealed class ListWebhookDeliveriesQueryHandler(IWebhookReadStore store, IOwnershipGuard ownership, TimeProvider clock)
    : IRequestHandler<ListWebhookDeliveriesQuery, ValueTask<PagedResult<WebhookDeliveryModel>>>
{
    public async ValueTask<PagedResult<WebhookDeliveryModel>> Handle(
        ListWebhookDeliveriesQuery request,
        CancellationToken cancellationToken)
    {
        var webhook = await store.GetAsync(request.WebhookId, cancellationToken)
                      ?? throw new NotFoundException("Webhook", request.WebhookId);
        await ownership.EnsureReachesAsync(webhook.GroupId, webhook.Name, cancellationToken);

        // What the sweep has not reached yet is past the log's age all the same, so it is not shown.
        return await store.ListDeliveriesAsync(
            webhook.Id, clock.GetUtcNow() - WebhookDelivery.KeptFor, request.Page, request.PageSize, cancellationToken);
    }
}

/// <summary>The deliveries of <see cref="ListWebhookDeliveriesQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListWebhookDeliveriesPageQuery(ListWebhookDeliveriesQuery Filter, PagingArguments Paging)
    : IQuery<ListWebhookDeliveriesPageQuery, Page<WebhookDeliveryModel>>;

internal sealed class ListWebhookDeliveriesPageQueryHandler(
    IWebhookReadStore store,
    IOwnershipGuard ownership,
    TimeProvider clock) : IRequestHandler<ListWebhookDeliveriesPageQuery, ValueTask<Page<WebhookDeliveryModel>>>
{
    public async ValueTask<Page<WebhookDeliveryModel>> Handle(
        ListWebhookDeliveriesPageQuery request,
        CancellationToken cancellationToken)
    {
        var webhook = await store.GetAsync(request.Filter.WebhookId, cancellationToken)
                      ?? throw new NotFoundException("Webhook", request.Filter.WebhookId);
        await ownership.EnsureReachesAsync(webhook.GroupId, webhook.Name, cancellationToken);

        return await store.ListDeliveriesPageAsync(
            webhook.Id, clock.GetUtcNow() - WebhookDelivery.KeptFor, request.Paging, cancellationToken);
    }
}

/// <summary>
/// The webhooks that hear of an environment, a component or a resource (ADR020). These are the webhooks of its owner,
/// and of each group above it that covers subgroups, whose narrowing lets its events through. They are ordered nearest
/// group first, then by name.
/// </summary>
/// <remarks>
/// It lets whoever changes the entity see who is told about it. Only what the reader may read is listed. A webhook's
/// URL and log belong to its group, so a webhook of a group above that the reader does not reach is left out rather
/// than refused. A webhook is listed whatever state it is in, because the page says who hears of the entity, not who
/// is listening at this moment.
/// </remarks>
/// <param name="EntityType"><c>environment</c>, <c>component</c> or <c>resource</c>.</param>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListWebhooksForEntityQuery(string EntityType, Guid EntityId)
    : IQuery<ListWebhooksForEntityQuery, IReadOnlyList<EntityWebhookModel>>;

internal sealed class ListWebhooksForEntityQueryHandler(
    IWebhookReader webhooks,
    IGroupReader groups,
    IEnvironmentReader environments,
    IComponentReader components,
    IResourceReader resources,
    IOwnershipGuard ownership) : IRequestHandler<ListWebhooksForEntityQuery, ValueTask<IReadOnlyList<EntityWebhookModel>>>
{
    public async ValueTask<IReadOnlyList<EntityWebhookModel>> Handle(
        ListWebhooksForEntityQuery request,
        CancellationToken cancellationToken)
    {
        var entity = request.EntityType.Trim().ToLowerInvariant() switch
        {
            DeliveryEntityTypes.Environment => EntityRef.To(DeliveryEntityTypes.Environment, request.EntityId),
            CatalogEntityTypes.Component => EntityRef.To(CatalogEntityTypes.Component, request.EntityId),
            CatalogEntityTypes.Resource => EntityRef.To(CatalogEntityTypes.Resource, request.EntityId),
            _ => throw new OrchestratorDomainException(
                $"'{request.EntityType}' is not something a webhook is narrowed to. Expected one of: environment, component, "
                + "resource.")
        };

        var ownerId = entity.Type switch
        {
            DeliveryEntityTypes.Environment => (await environments.GetAsync(entity.Id, cancellationToken))?.OwnerId,
            CatalogEntityTypes.Component => (await components.GetAsync(entity.Id, cancellationToken))?.OwnerId,
            _ => (await resources.GetAsync(entity.Id, cancellationToken))?.OwnerId
        };

        if (ownerId is not { } owner)
            return [];

        var chain = await groups.GetAncestorIdsAsync(owner, cancellationToken);
        var nearness = chain.Select((groupId, depth) => (groupId, depth)).ToDictionary(step => step.groupId, step => step.depth);
        var hearing = (await webhooks.GetForGroupsAsync(chain, cancellationToken))
            .Where(webhook => (webhook.OwnerId == owner || webhook.IncludeSubgroups) && webhook.HearsOf(entity))
            .OrderBy(webhook => nearness[webhook.OwnerId])
            .ThenBy(webhook => webhook.Name, StringComparer.OrdinalIgnoreCase);

        var listed = new List<EntityWebhookModel>();
        var groupNames = new Dictionary<Guid, string>();

        foreach (var webhook in hearing)
        {
            if (!await ownership.ReachesAsync(webhook.OwnerId, cancellationToken))
                continue;

            if (!groupNames.TryGetValue(webhook.OwnerId, out var groupName))
            {
                groupName = (await groups.GetAsync(webhook.OwnerId, cancellationToken))?.Name ?? string.Empty;
                groupNames[webhook.OwnerId] = groupName;
            }

            listed.Add(new EntityWebhookModel(
                webhook.Id, webhook.Name, webhook.OwnerId, groupName,
                [.. webhook.EventTypes.Where(WebhookEventTypes.IsNarrowable)]));
        }

        return listed;
    }
}

/// <summary>
/// The groups whose environments, components and resources a webhook of a group may be narrowed to: the group, and
/// every group below it when the webhook covers subgroups (ADR020).
/// </summary>
/// <remarks>
/// The add and change sheets read their pickers' owners from this, so that they offer what the command accepts.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListWebhookCoveredGroupsQuery(Guid GroupId, bool IncludeSubgroups)
    : IQuery<ListWebhookCoveredGroupsQuery, IReadOnlyList<Guid>>;

internal sealed class ListWebhookCoveredGroupsQueryHandler(IGroupReader groups, IOwnershipGuard ownership)
    : IRequestHandler<ListWebhookCoveredGroupsQuery, ValueTask<IReadOnlyList<Guid>>>
{
    public async ValueTask<IReadOnlyList<Guid>> Handle(ListWebhookCoveredGroupsQuery request, CancellationToken cancellationToken)
    {
        var group = await groups.GetAsync(request.GroupId, cancellationToken)
                    ?? throw new NotFoundException("Group", request.GroupId);
        await ownership.EnsureReachesAsync(group.Id, group.Name, cancellationToken);

        return request.IncludeSubgroups ? await groups.GetSubtreeIdsAsync(group.Id, cancellationToken) : [group.Id];
    }
}

/// <summary>Every type a webhook may be sent, with what it means — what the picker offers.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsRead)]
public sealed record ListWebhookEventTypesQuery : IQuery<ListWebhookEventTypesQuery, IReadOnlyList<WebhookEventTypeModel>>;

internal sealed class ListWebhookEventTypesQueryHandler
    : IRequestHandler<ListWebhookEventTypesQuery, ValueTask<IReadOnlyList<WebhookEventTypeModel>>>
{
    public ValueTask<IReadOnlyList<WebhookEventTypeModel>> Handle(
        ListWebhookEventTypesQuery request,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<WebhookEventTypeModel>>(
        [
            .. WebhookEventCatalog.Subscribable.Select(definition => new WebhookEventTypeModel(
                definition.Type, definition.Family!.Value.ToString(), definition.Description, definition.DataSchema))
        ]);
}
