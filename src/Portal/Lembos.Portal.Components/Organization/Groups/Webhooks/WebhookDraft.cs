using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

/// <summary>
/// What the add and change sheets edit, and the commands they send it as (ADR020).
/// </summary>
/// <remarks>
/// Both sheets use one shape, drawn by one <see cref="WebhookForm"/>. What a webhook says about itself is the same
/// question whether the webhook is new or not. A section written twice drifts apart between the two sheets.
/// </remarks>
public sealed class WebhookDraft
{
    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// The types the webhook is sent, in the catalog's order. A new webhook has none. A receiver is written for the
    /// events it handles. If every type were ticked in advance, the receiver would be sent the types it ignores, or
    /// refuses.
    /// </summary>
    public IReadOnlyList<string> EventTypes { get; set; } = [];

    public bool IncludeSubgroups { get; set; } = true;

    /// <summary>The environments its run and release events are narrowed to. None means every environment.</summary>
    public IReadOnlyList<WebhookPick> Environments { get; set; } = [];

    /// <summary>
    /// The components and resources its events are narrowed to. None means everything the group hears of.
    /// </summary>
    public IReadOnlyList<WebhookPick> Subjects { get; set; } = [];

    public static WebhookDraft Of(IWebhookFields webhook) => new()
    {
        Name = webhook.Name,
        Url = webhook.Url,
        EventTypes = [.. webhook.EventTypes],
        IncludeSubgroups = webhook.IncludeSubgroups,
        Environments = [.. webhook.Environments.Select(WebhookPick.Of)],
        Subjects = [.. webhook.Subjects.Select(WebhookPick.Of)]
    };

    /// <summary>
    /// Whether the URL differs from <paramref name="url"/>. A new endpoint is sent a test event first.
    /// </summary>
    public bool MovesFrom(string url) => !string.Equals(Url.Trim(), url, StringComparison.Ordinal);

    public AddGroupWebhookInput ToAdd(Guid groupId) => new()
    {
        GroupId = groupId,
        Name = Name.Trim(),
        Url = Url.Trim(),
        EventTypes = [.. EventTypes],
        IncludeSubgroups = IncludeSubgroups,
        EnvironmentIds = EnvironmentIds,
        SubjectIds = SubjectIds
    };

    /// <summary>The change, expecting the version <paramref name="webhook"/> was read at.</summary>
    /// <remarks>
    /// So a change somebody else saved since the sheet opened is refused rather than overwritten (ADR008).
    /// </remarks>
    public UpdateGroupWebhookInput ToUpdate(IWebhookFields webhook) => new()
    {
        Id = webhook.Id,
        Name = Name.Trim(),
        Url = Url.Trim(),
        EventTypes = [.. EventTypes],
        IncludeSubgroups = IncludeSubgroups,
        EnvironmentIds = EnvironmentIds,
        SubjectIds = SubjectIds,
        ExpectedConcurrencyToken = webhook.Audit.ConcurrencyToken
    };

    private List<Guid> EnvironmentIds => [.. Environments.Select(environment => environment.Id)];

    private List<WebhookSubjectInput> SubjectIds =>
        [.. Subjects.Select(subject => new WebhookSubjectInput { Type = subject.Type, Id = subject.Id })];
}
