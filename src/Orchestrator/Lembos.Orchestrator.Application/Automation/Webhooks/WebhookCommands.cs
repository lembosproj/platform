using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Webhooks;

// A group's webhooks are changed as its notification destinations are: under organization:groups:write, by whoever
// reaches the group (ADR006, ADR020).

/// <summary>A webhook's signing key, shown this once: when the webhook is added, and when its key is rotated.</summary>
/// <param name="SigningKey">
/// In Standard Webhooks' form, including the <c>whsec_</c> prefix. This is the value a receiver's library is given.
/// </param>
public sealed record WebhookSigningKeyModel(Guid WebhookId, string SigningKey);

/// <summary>A component or resource a webhook is narrowed to.</summary>
public sealed record WebhookSubjectDto(
    [property: AcceptedValues(CatalogEntityTypes.Component, CatalogEntityTypes.Resource)] string Type,
    Guid Id);

/// <summary>
/// Adds a webhook to a group, with a signing key of its own. The key is returned this once. Nothing is sent to the
/// webhook until its endpoint accepts the signed test event that is sent to it now.
/// </summary>
/// <param name="EventTypes">Each is a type from the event catalog.</param>
/// <param name="IncludeSubgroups">Whether events about what the group's subgroups own reach it too.</param>
/// <param name="EnvironmentIds">
/// The environments its workflow and instance events are narrowed to. Each is owned by the group, or by a subgroup
/// when the webhook covers subgroups. None means every environment.
/// </param>
/// <param name="SubjectIds">
/// The components and resources the events are narrowed to, owned in the same way as the environments. None means all.
/// </param>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record AddGroupWebhookCommand(
    Guid GroupId,
    string Name,
    string Url,
    IReadOnlyList<string> EventTypes,
    bool IncludeSubgroups = true,
    IReadOnlyList<Guid>? EnvironmentIds = null,
    IReadOnlyList<WebhookSubjectDto>? SubjectIds = null) : ICommand<AddGroupWebhookCommand, WebhookSigningKeyModel>;

internal sealed class AddGroupWebhookCommandHandler(
    IWebhookRepository repository,
    IGroupReader groups,
    ICredentialRepository credentials,
    ICredentialProtector protector,
    WebhookNarrowingCheck narrowing,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<AddGroupWebhookCommand, ValueTask<WebhookSigningKeyModel>>
{
    public async ValueTask<WebhookSigningKeyModel> Handle(AddGroupWebhookCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var group = await groups.GetAsync(request.GroupId, cancellationToken)
                    ?? throw new NotFoundException("Group", request.GroupId);
        await ownership.EnsureReachesAsync(group.Id, group.Name, cancellationToken);

        var eventTypes = RequestMapping.ToWebhookEventTypes(request.EventTypes);
        var url = Webhook.NormalizeUrl(request.Url);
        await WebhookHandlers.EnsureUrlIsFreeAsync(repository, group, url, exceptId: null, cancellationToken);
        var (environmentIds, subjectIds) = await narrowing.EnsurePickableAsync(
            group, request.IncludeSubgroups, request.EnvironmentIds, request.SubjectIds, cancellationToken);

        var key = WebhookSigningKeyIssuer.New();
        var credential = WebhookSigningKeyIssuer.Create(credentials, protector, group, request.Name.Trim(), key, actorId);
        var webhook = new Webhook(
            group.Id, request.Name, url, credential.Id, eventTypes, request.IncludeSubgroups, environmentIds, subjectIds,
            actorId);

        repository.Add(webhook);
        return new WebhookSigningKeyModel(webhook.Id, key);
    }
}

/// <summary>
/// Changes a webhook's name, where it posts, what it is sent, whether it covers subgroups and what it is narrowed to.
/// It replaces all of these at once, as the sheet shows them. A new URL waits for its endpoint to accept a test event
/// before anything else is sent there.
/// </summary>
/// <param name="EventTypes">Each is a type from the event catalog.</param>
/// <param name="EnvironmentIds">
/// The environments it is narrowed to, picked the same way as when the webhook is added. None means every environment.
/// </param>
/// <param name="SubjectIds">
/// The components and resources it is narrowed to. None means everything its group owns.
/// </param>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record UpdateGroupWebhookCommand(
    Guid Id,
    string Name,
    string Url,
    IReadOnlyList<string> EventTypes,
    bool IncludeSubgroups,
    IReadOnlyList<Guid> EnvironmentIds,
    IReadOnlyList<WebhookSubjectDto> SubjectIds,
    long? ExpectedConcurrencyToken = null) : ICommand<UpdateGroupWebhookCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateGroupWebhookCommandHandler(
    IWebhookRepository repository,
    IGroupReader groups,
    WebhookNarrowingCheck narrowing,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<UpdateGroupWebhookCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateGroupWebhookCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var webhook = await WebhookHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var eventTypes = RequestMapping.ToWebhookEventTypes(request.EventTypes);
        var url = Webhook.NormalizeUrl(request.Url);
        var group = await groups.GetAsync(webhook.OwnerId, cancellationToken)
                    ?? throw new NotFoundException("Group", webhook.OwnerId);

        if (url != webhook.Url)
            await WebhookHandlers.EnsureUrlIsFreeAsync(repository, group, url, webhook.Id, cancellationToken);

        // Every pick is asked again, not only the new ones: a webhook that stops covering subgroups cannot keep a
        // subgroup's component it no longer hears of.
        var (environmentIds, subjectIds) = await narrowing.EnsurePickableAsync(
            group, request.IncludeSubgroups, request.EnvironmentIds, request.SubjectIds, cancellationToken);

        webhook.Update(request.Name, url, eventTypes, request.IncludeSubgroups, environmentIds, subjectIds, actorId);
        return webhook.Id;
    }
}

/// <summary>Stops sending a webhook anything new until it is resumed.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record SuspendGroupWebhookCommand(Guid Id) : ICommand<SuspendGroupWebhookCommand>;

internal sealed class SuspendGroupWebhookCommandHandler(
    IWebhookRepository repository,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<SuspendGroupWebhookCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SuspendGroupWebhookCommand request, CancellationToken cancellationToken)
    {
        var webhook = await WebhookHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        webhook.Pause(principal.RequirePrincipalId());
        return webhook.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record ResumeGroupWebhookCommand(Guid Id) : ICommand<ResumeGroupWebhookCommand>;

internal sealed class ResumeGroupWebhookCommandHandler(
    IWebhookRepository repository,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<ResumeGroupWebhookCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ResumeGroupWebhookCommand request, CancellationToken cancellationToken)
    {
        var webhook = await WebhookHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        webhook.Resume(principal.RequirePrincipalId());
        return webhook.Id;
    }
}

/// <summary>
/// Replaces a webhook's signing key, and returns the new key this once. The previous key goes on signing beside the new
/// one for <see cref="SigningKeyCredential.Overlap"/>. So the receiver can change to the new key without refusing what
/// arrives during the change.
/// </summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record RotateWebhookSigningKeyCommand(Guid Id) : ICommand<RotateWebhookSigningKeyCommand, WebhookSigningKeyModel>;

internal sealed class RotateWebhookSigningKeyCommandHandler(
    IWebhookRepository repository,
    ICredentialRepository credentials,
    ICredentialProtector protector,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<RotateWebhookSigningKeyCommand, ValueTask<WebhookSigningKeyModel>>
{
    public async ValueTask<WebhookSigningKeyModel> Handle(RotateWebhookSigningKeyCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var webhook = await WebhookHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var credential = await credentials.GetAsync(webhook.SigningKeyId, cancellationToken) as SigningKeyCredential
                         ?? throw new NotFoundException("Credential", webhook.SigningKeyId);

        var key = WebhookSigningKeyIssuer.New();
        credential.Rotate(WebhookSigningKeyIssuer.Protect(protector, key), clock.GetUtcNow(), actorId);
        credentials.Update(credential);

        return new WebhookSigningKeyModel(webhook.Id, key);
    }
}

/// <summary>Removes a webhook, its delivery log and its signing key: nothing more is posted to it.</summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record RemoveGroupWebhookCommand(Guid Id) : ICommand<RemoveGroupWebhookCommand>;

internal sealed class RemoveGroupWebhookCommandHandler(
    IWebhookRepository repository,
    ICredentialRepository credentials,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<RemoveGroupWebhookCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveGroupWebhookCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var webhook = await WebhookHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        webhook.Remove(actorId);
        repository.Remove(webhook);

        if (await credentials.GetAsync(webhook.SigningKeyId, cancellationToken) is { } credential)
        {
            credential.Remove(actorId);
            credentials.Remove(credential);
        }

        return webhook.Id;
    }
}

/// <summary>
/// Sends a webhook its signed test event. This connects a webhook that is still waiting, or checks that a connected
/// webhook still answers.
/// </summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record SendWebhookTestEventCommand(Guid Id) : ICommand<SendWebhookTestEventCommand>;

internal sealed class SendWebhookTestEventCommandHandler(
    IWebhookRepository repository,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<SendWebhookTestEventCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SendWebhookTestEventCommand request, CancellationToken cancellationToken)
    {
        var webhook = await WebhookHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        webhook.RequestVerification(principal.RequirePrincipalId());
        return webhook.Id;
    }
}

/// <summary>
/// Sends a delivery again — the same event, under the same id — to the webhook's endpoint as it is now.
/// </summary>
[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record RedeliverWebhookDeliveryCommand(Guid Id) : ICommand<RedeliverWebhookDeliveryCommand>;

internal sealed class RedeliverWebhookDeliveryCommandHandler(
    IWebhookDeliveryRepository deliveries,
    IWebhookRepository repository,
    IOwnershipGuard ownership) : IRequestHandler<RedeliverWebhookDeliveryCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RedeliverWebhookDeliveryCommand request, CancellationToken cancellationToken)
    {
        var delivery = await deliveries.GetAsync(request.Id, cancellationToken)
                       ?? throw new NotFoundException("WebhookDelivery", request.Id);
        await WebhookHandlers.LoadAsync(repository, ownership, delivery.WebhookId, cancellationToken);

        delivery.Redeliver();
        return delivery.Id;
    }
}

/// <summary>
/// Says whether what a webhook is narrowed to may be picked. Each environment, component and resource must exist and
/// must be owned by the webhook's group, or by one of its subgroups when the webhook covers them. The caller must also
/// reach it (ADR020).
/// </summary>
/// <remarks>
/// This is checked here rather than by the webhook, because it is a question about other aggregates. Without it, a
/// webhook could be narrowed to another team's work, which its group never hears of. That pick could never match, but
/// it would be shown as if it did.
/// </remarks>
internal sealed class WebhookNarrowingCheck(
    IEnvironmentReader environments,
    IComponentReader components,
    IResourceReader resources,
    IGroupReader groups,
    IOwnershipGuard ownership)
{
    public async ValueTask<(IReadOnlyList<Guid> EnvironmentIds, IReadOnlyList<EntityRef> SubjectIds)> EnsurePickableAsync(
        Group group,
        bool includeSubgroups,
        IReadOnlyList<Guid>? environmentIds,
        IReadOnlyList<WebhookSubjectDto>? subjectIds,
        CancellationToken ct)
    {
        var picked = environmentIds?.Distinct().ToList() ?? [];
        var subjects = RequestMapping.ToWebhookSubjects(subjectIds);

        foreach (var environmentId in picked)
        {
            var environment = await environments.GetAsync(environmentId, ct)
                              ?? throw new OrchestratorDomainException(
                                  $"There is no environment {environmentId} to narrow the webhook to.");
            await EnsureOwnedAsync(group, includeSubgroups, environment.OwnerId, "environment", environment.Name.ToString(), ct);
        }

        foreach (var subject in subjects)
        {
            (Guid OwnerId, string Name) found = subject.Type switch
            {
                CatalogEntityTypes.Component when await components.GetAsync(subject.Id, ct) is { } component =>
                    (component.OwnerId, component.Name.ToString()),
                CatalogEntityTypes.Resource when await resources.GetAsync(subject.Id, ct) is { } resource =>
                    (resource.OwnerId, resource.Name.ToString()),
                _ => throw new OrchestratorDomainException($"There is no {subject.Type} {subject.Id} to narrow the webhook to.")
            };

            await EnsureOwnedAsync(group, includeSubgroups, found.OwnerId, subject.Type, found.Name, ct);
        }

        return (picked, subjects);
    }

    private async ValueTask EnsureOwnedAsync(
        Group group,
        bool includeSubgroups,
        Guid ownerId,
        string type,
        string name,
        CancellationToken ct)
    {
        if (ownerId != group.Id
            && !(includeSubgroups && (await groups.GetAncestorIdsAsync(ownerId, ct)).Contains(group.Id)))
        {
            var owner = (await groups.GetAsync(ownerId, ct))?.Name ?? "another group";

            throw new OrchestratorDomainException(includeSubgroups
                ? $"The {type} {name} is {owner}'s, which is neither {group.Name} nor one of its subgroups. A webhook is "
                  + "narrowed only to what its group hears of."
                : $"The {type} {name} is {owner}'s, not {group.Name}'s. A webhook that does not cover subgroups is narrowed "
                  + "only to what its own group owns.");
        }

        await ownership.EnsureReachesAsync(ownerId, name, ct);
    }
}

internal static class WebhookHandlers
{
    internal const string EntityType = "Webhook";

    /// <summary>A webhook, once the caller is known to reach the group that owns it.</summary>
    internal static ValueTask<Webhook> LoadAsync(
        IWebhookRepository repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(repository.GetAsync, ownership, id, EntityType, webhook => webhook.Name, ct);

    /// <summary>
    /// Refuses a second webhook of one group posting to the same URL: its receiver would receive every event twice,
    /// each signed with a different key.
    /// </summary>
    internal static async ValueTask EnsureUrlIsFreeAsync(
        IWebhookRepository repository,
        Group group,
        string url,
        Guid? exceptId,
        CancellationToken ct)
    {
        if ((await repository.GetForGroupsAsync([group.Id], ct)).FirstOrDefault(existing => existing.Url == url && existing.Id != exceptId)
            is { } taken)
        {
            throw new OrchestratorDomainException($"{group.Name}'s webhook {taken.Name} already posts to {url}.");
        }
    }
}
