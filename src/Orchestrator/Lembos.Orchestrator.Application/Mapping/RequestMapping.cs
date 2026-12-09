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

    /// <remarks>
    /// The API returns these sets as GraphQL enums, named <c>OPEN_API</c> where the code says <c>OpenApi</c>. Both are
    /// accepted, in any case, so a client can send back a value it read. The refusal names them as the API does.
    /// </remarks>
    public static TEnum ToEnum<TEnum>(string value, string field) where TEnum : struct, Enum =>
        TryEnum<TEnum>(value, out var parsed)
            ? parsed
            : throw new OrchestratorDomainException(
                $"'{value}' is not a valid {field}. Accepted values: {string.Join(", ", Enum.GetNames<TEnum>().Select(WireName))}.");

    /// <summary>A list filter's value: null when none was given, refused when it is not one of the set.</summary>
    /// <remarks>
    /// Refused rather than ignored. A filter that skipped a value it could not read returned every row, so a client
    /// that sent <c>OPEN_API</c>, as the API names it, was told every type was one.
    /// </remarks>
    public static TEnum? ToFilter<TEnum>(string? value, string field) where TEnum : struct, Enum =>
        string.IsNullOrWhiteSpace(value) ? null : ToEnum<TEnum>(value, field);

    /// <summary>A lifecycle filter's value, as <see cref="ToFilter{TEnum}"/> does for an enum.</summary>
    public static LifecycleStage? ToLifecycleFilter(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : ToLifecycleStage(value);

    /// <summary>
    /// An enum value as the API names it: words in capitals, joined by underscores, as Hot Chocolate names a GraphQL
    /// enum's values. <c>SchemaSurfaceTests</c> holds the two to the same names.
    /// </summary>
    public static string WireName(string name)
    {
        var words = new System.Text.StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            var current = name[index];
            var startsWord = index > 0 && char.IsUpper(current)
                             && (char.IsLower(name[index - 1]) || char.IsDigit(name[index - 1])
                                 || (index + 1 < name.Length && char.IsLower(name[index + 1]) && char.IsUpper(name[index - 1])));
            if (startsWord)
                words.Append('_');
            words.Append(char.ToUpperInvariant(current));
        }

        return words.ToString();
    }

    private static bool TryEnum<TEnum>(string value, out TEnum parsed) where TEnum : struct, Enum =>
        Enum.TryParse(value.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out parsed) && Enum.IsDefined(parsed);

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

        return TryEnum<NotificationChannel>(value, out var parsed) && posting.Contains(parsed)
            ? parsed
            : throw new OrchestratorDomainException(
                $"'{value}' is not a valid {field}. Accepted values: {string.Join(", ", posting.Select(channel => WireName(channel.ToString())))}.");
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
