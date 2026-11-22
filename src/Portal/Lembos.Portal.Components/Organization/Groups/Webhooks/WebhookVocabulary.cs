using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using MudBlazor;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

/// <summary>The status of a webhook's connection to its endpoint, as the Orchestrator sends it (ADR020).</summary>
public static class WebhookConnections
{
    /// <summary>
    /// The webhook was added, or moved to a new URL. It waits for its endpoint to accept the signed test event. Nothing
    /// else is sent there until the endpoint does.
    /// </summary>
    public const string Pending = "Pending";

    public const string Connected = "Connected";
}

/// <summary>A webhook's state as one word, as the list of a group's webhooks shows it.</summary>
public static class WebhookStates
{
    /// <summary>
    /// Its endpoint has not accepted the signed test event. Nothing else is sent there until it does.
    /// </summary>
    public const string Waiting = "Waiting";

    public const string Sending = "Sending";

    public const string Paused = "Paused";

    /// <summary>Paused is checked first. A paused webhook is sent nothing, whatever its endpoint answered.</summary>
    public static string Of(IWebhookFields webhook) =>
        webhook.IsPaused ? Paused
        : webhook.Connection == WebhookConnections.Pending ? Waiting
        : Sending;
}

/// <summary>Where a webhook is read: its group's Webhooks tab, with the webhook open beside the list.</summary>
public static class WebhookLinks
{
    /// <summary>The query parameter naming the webhook open beside the list.</summary>
    public const string OpenParam = "webhook";

    public static string Tab(Guid groupId) => $"{EntityTypes.Groups.HrefFor(groupId)}?tab={TabKeys.Webhooks}";

    public static string Open(Guid groupId, Guid webhookId) => $"{Tab(groupId)}&{OpenParam}={webhookId}";
}

/// <summary>
/// The catalog's families, by the names the Orchestrator gives them and by the labels a reader sees (ADR020).
/// </summary>
public static class WebhookFamilies
{
    /// <summary>
    /// Events about the instance step groups of provision and release workflows. A plan waits for approval, and is
    /// approved or rejected. A group starts, succeeds, fails or is cancelled. Every type in the family starts with
    /// <c>workflow.group.</c>.
    /// </summary>
    public const string Workflows = "Workflows";

    public const string Checks = "Checks";

    /// <summary>
    /// Events about what is deployed at a component's or a resource's instance: drift found, and drift put right.
    /// </summary>
    public const string Instances = "Instances";

    /// <summary>What a family is called on the Webhooks tab. The label says what its events are about.</summary>
    public static string Label(string family) => family switch
    {
        Workflows => "Workflow groups",
        _ => family
    };
}

/// <summary>The types from one family that a webhook is sent, as its row shows them.</summary>
/// <param name="Family">
/// The family as the catalog names it: <c>Workflows</c>, <c>Checks</c> or <c>Instances</c>.
/// </param>
/// <param name="Of">How many types the family has in all.</param>
/// <param name="Types">The ones the webhook is sent, in the catalog's order.</param>
public sealed record WebhookFamilyChoice(string Family, int Of, IReadOnlyList<string> Types)
{
    public bool Whole => Types.Count == Of;

    /// <summary>
    /// "All checks" when the whole family is chosen. The one or two chosen types, by name. Otherwise how many of how
    /// many, because more names would not fit a chip.
    /// </summary>
    public string Label => Whole
        ? $"All {WebhookFamilies.Label(Family).ToLowerInvariant()}"
        : Types.Count <= 2
            ? $"{WebhookFamilies.Label(Family)}: {string.Join(", ", Types.Select(WebhookEvents.Event))}"
            : $"{WebhookFamilies.Label(Family)}: {Types.Count} of {Of}";
}

/// <summary>The event catalog as the Webhooks tab and its sheets read it (ADR020).</summary>
public static class WebhookEvents
{
    /// <summary>What every type the platform publishes starts with — the namespace, not part of what it says.</summary>
    private const string Namespace = "dev.lembos.";

    /// <summary>
    /// The catalog grouped by family, each in the catalog's own order. These are the picker's sections.
    /// </summary>
    public static IReadOnlyList<IGrouping<string, TEntry>> Families<TEntry>(IReadOnlyList<TEntry> catalog)
        where TEntry : IWebhookEventTypeFields =>
        [.. catalog.GroupBy(entry => entry.Family, StringComparer.Ordinal)];

    /// <summary>
    /// A webhook's types by family, in the catalog's order. A family that the webhook is sent no type from is left out.
    /// </summary>
    /// <remarks>
    /// A row shows one chip per family rather than one chip per type. Nine chips on a row say less than "All workflow
    /// groups" and "Checks: failed". A family taken whole is the most common choice, and a row should say it in two
    /// words.
    /// </remarks>
    public static IReadOnlyList<WebhookFamilyChoice> ByFamily(
        IReadOnlyList<string> chosen,
        IReadOnlyList<IWebhookEventTypeFields> catalog)
    {
        var sent = chosen.ToHashSet(StringComparer.Ordinal);

        return
        [
            .. Families(catalog)
                .Select(family => new WebhookFamilyChoice(
                    family.Key, family.Count(), [.. family.Select(entry => entry.Type).Where(sent.Contains)]))
                .Where(family => family.Types.Count > 0)
        ];
    }

    /// <summary>
    /// A type without the namespace that every type shares, for example <c>check.failed</c>. A delivery's row starts
    /// with it.
    /// </summary>
    public static string Short(string type) =>
        type.StartsWith(Namespace, StringComparison.Ordinal) ? type[Namespace.Length..] : type;

    /// <summary>
    /// What happened, without its family, for a chip that already names the family. <c>dev.lembos.check.recovered</c>
    /// is "recovered", and <c>dev.lembos.workflow.group.awaiting-approval</c> is "awaiting approval".
    /// </summary>
    public static string Event(string type)
    {
        var name = Short(type);

        if (name.StartsWith(WorkflowGroup, StringComparison.Ordinal))
            return name[WorkflowGroup.Length..].Replace('.', ' ').Replace('-', ' ');

        var family = name.IndexOf('.', StringComparison.Ordinal);

        return (family < 0 ? name : name[(family + 1)..]).Replace('.', ' ').Replace('-', ' ');
    }

    /// <summary>What every type of the Workflows family starts with: its events are all about a group.</summary>
    private const string WorkflowGroup = "workflow.group.";

    /// <summary>
    /// The page of what a delivery is about, when the Portal has one. A group is read on its subject's page.
    /// </summary>
    public static EntityType? SubjectPage(string subjectType) =>
        EntityTypes.All.FirstOrDefault(candidate => candidate.TypeName == subjectType && candidate.Built);
}

/// <summary>
/// An environment, component or resource a webhook is narrowed to, as the sheet holds it: what the command sends, and
/// the name it is shown by.
/// </summary>
/// <param name="Type"><c>environment</c>, <c>component</c> or <c>resource</c>.</param>
public sealed record WebhookPick(string Type, Guid Id, string Name)
{
    public const string Environment = "environment";
    public const string Component = "component";
    public const string Resource = "resource";

    /// <summary>A pick as the server answered it. It has a name even when the thing it names was removed.</summary>
    public static WebhookPick Of(IWebhookNarrowingFields narrowing) =>
        new(narrowing.Type, narrowing.Id, narrowing.Name ?? $"a removed {narrowing.Type}");
}

/// <summary>What a webhook's workflow group events are narrowed to, as its row says it (ADR020).</summary>
public static class WebhookNarrowings
{
    /// <summary>
    /// Past this many names, a line says how many more there are rather than naming them. Its tooltip names them all.
    /// </summary>
    private const int Named = 2;

    /// <summary><c>In northwind/production</c>. Null when the webhook is not narrowed to environments.</summary>
    public static string? Environments(IReadOnlyList<IWebhookNarrowingFields> environments) =>
        environments.Count == 0 ? null : $"In {Names(environments)}";

    /// <summary>
    /// <c>About payments/api and 2 more</c>. Null when the webhook is not narrowed to components or resources.
    /// </summary>
    public static string? Subjects(IReadOnlyList<IWebhookNarrowingFields> subjects) =>
        subjects.Count == 0 ? null : $"About {Names(subjects)}";

    /// <summary>Every name, for the tooltip of a line that leaves some out.</summary>
    public static string All(IReadOnlyList<IWebhookNarrowingFields> picked) =>
        string.Join(", ", picked.Select(pick => WebhookPick.Of(pick).Name));

    private static string Names(IReadOnlyList<IWebhookNarrowingFields> picked)
    {
        var names = picked.Select(pick => WebhookPick.Of(pick).Name).ToList();

        return names.Count <= Named
            ? string.Join(" and ", names)
            : $"{string.Join(", ", names.Take(Named))} and {names.Count - Named} more";
    }
}

/// <summary>The status of one delivery, as the Orchestrator sends it.</summary>
public static class WebhookDeliveryStatuses
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Failed = "Failed";

    /// <summary>
    /// What a delivery's chip shows: due and not yet tried, being tried again, accepted, or given up on.
    /// </summary>
    /// <remarks>
    /// A pending delivery that has been tried is a different fact from one that has not been tried. It has an answer
    /// from the endpoint that is worth reading beside it. It is retrying rather than waiting its turn.
    /// </remarks>
    public static (string Label, Color Color) Of(string status, int attempts) => status switch
    {
        Sent => ("Sent", Color.Success),
        Failed => ("Failed", Color.Error),
        _ when attempts > 0 => ("Retrying", Color.Warning),
        _ => ("Queued", Color.Default)
    };
}
