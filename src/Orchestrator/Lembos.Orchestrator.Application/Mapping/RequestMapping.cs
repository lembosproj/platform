using Lembos.Core.Automation;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Mapping;

/// <summary>
/// Turns wire primitives into domain types.
/// </summary>
/// <remarks>
/// The contract carries strings where the domain carries closed sets, so an invalid value is stopped here. Each failure
/// names the field and the accepted values. A caller who sent <c>"buisness-area"</c> needs to know what was expected,
/// not that an enum parse failed.
/// </remarks>
public static class RequestMapping
{
    public static QualifiedName ToQualifiedName(string value, string field = "name")
    {
        if (!QualifiedName.TryParse(value, out var name))
            throw new OrchestratorDomainException(
                $"'{value}' is not a valid {field}. Expected 'namespace/name' or 'name', using lowercase "
                + "alphanumerics and hyphens, each segment at most 63 characters.");
        return name;
    }

    public static TEnum ToEnum<TEnum>(string value, string field) where TEnum : struct, Enum
    {
        if (!Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            throw new OrchestratorDomainException(
                $"'{value}' is not a valid {field}. Accepted values: {string.Join(", ", Enum.GetNames<TEnum>())}.");
        return parsed;
    }

    /// <summary>
    /// What a person decided for each policy at a step that waits for approvals: whether they agree to it.
    /// </summary>
    public static IReadOnlyList<(Guid PolicyId, bool Agrees)> ToDecisions(IReadOnlyList<PolicyDecisionInput> decisions) =>
    [
        .. decisions.Select(decision =>
            (decision.PolicyId, ToEnum<PolicyDecision>(decision.Decision, "decision") == PolicyDecision.Approve))
    ];

    /// <summary>
    /// A channel that the platform posts to with a credential of its own, such as Slack's app or Teams' bot. A token to
    /// post is issued for such a channel. Email is not one: it is sent through the relay, like the rest of the
    /// platform's mail.
    /// </summary>
    public static NotificationChannel ToPostingChannel(string value, string field = "channel")
    {
        NotificationChannel[] posting = [NotificationChannel.Slack, NotificationChannel.Teams];

        return Enum.TryParse<NotificationChannel>(value, ignoreCase: true, out var parsed) && posting.Contains(parsed)
            ? parsed
            : throw new OrchestratorDomainException(
                $"'{value}' is not a valid {field}. Accepted values: {string.Join(", ", posting)}.");
    }

    public static LifecycleStage ToLifecycleStage(string value)
    {
        if (!LifecycleStage.TryParse(value, out var stage))
            throw new OrchestratorDomainException(
                $"'{value}' is not a valid lifecycle stage. Accepted values: "
                + $"{string.Join(", ", LifecycleStage.GetAll().Select(s => s.Value))}.");
        return stage;
    }

    /// <summary>
    /// The event types that a webhook is sent. Each is one that the catalog publishes. Duplicates count once.
    /// </summary>
    public static IReadOnlyList<string> ToWebhookEventTypes(IReadOnlyList<string> values, string field = "event type")
    {
        foreach (var value in values)
        {
            if (!WebhookEventTypes.IsSubscribable(value))
                throw new OrchestratorDomainException(
                    $"'{value}' is not a valid {field}. Accepted values: "
                    + $"{string.Join(", ", WebhookEventTypes.Subscribable.Select(type => type.Name))}.");
        }

        return [.. values.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The components and resources a webhook is narrowed to; duplicates count once.</summary>
    public static IReadOnlyList<EntityRef> ToWebhookSubjects(IReadOnlyList<WebhookSubjectDto>? subjects, string field = "subject type")
    {
        if (subjects is null or [])
            return [];

        var mapped = new List<EntityRef>(subjects.Count);
        foreach (var subject in subjects)
        {
            var type = subject.Type?.Trim().ToLowerInvariant() switch
            {
                CatalogEntityTypes.Component => CatalogEntityTypes.Component,
                CatalogEntityTypes.Resource => CatalogEntityTypes.Resource,
                _ => throw new OrchestratorDomainException(
                    $"'{subject.Type}' is not a valid {field}. Accepted values: {CatalogEntityTypes.Component}, "
                    + $"{CatalogEntityTypes.Resource}.")
            };

            mapped.Add(EntityRef.To(type, subject.Id));
        }

        return [.. mapped.Distinct()];
    }

    public static IReadOnlyList<EntityLink> ToLinks(IReadOnlyList<EntityLinkDto>? links) =>
        links is null or []
            ? []
            : [.. links.Where(link => link is not null)
                       .Select(link => new EntityLink(link.Url, link.Title, link.Icon, link.Type))];

    public static CatalogMetadata ToMetadata(
        string? description,
        IReadOnlyList<string>? tags,
        IReadOnlyList<EntityLinkDto>? links) =>
        new(description, tags, ToLinks(links));

    public static IReadOnlyList<CatalogDependency> ToDependencies(IReadOnlyList<CatalogDependencyDto>? dependencies)
    {
        if (dependencies is null or [])
            return [];

        var mapped = new List<CatalogDependency>(dependencies.Count);
        foreach (var dependency in dependencies)
        {
            var type = ToEnum<CatalogDependencyType>(dependency.Type, "dependency type");
            mapped.Add(new CatalogDependency(type, EntityRef.To(dependency.TargetType, dependency.TargetId)));
        }

        return mapped;
    }
}
