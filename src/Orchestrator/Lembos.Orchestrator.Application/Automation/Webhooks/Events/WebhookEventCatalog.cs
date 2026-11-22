using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;

namespace Lembos.Orchestrator.Application.Automation.Webhooks.Events;

/// <summary>One type the platform publishes: what it means, and the record its data is.</summary>
/// <param name="Description">One line, as a picker shows it beside the type.</param>
/// <param name="Payload">The record its data is serialized from, and its schema exported from.</param>
public sealed record WebhookEventDefinition(
    string Type,
    WebhookEventFamily? Family,
    string Description,
    Type Payload,
    int Version = 1)
{
    /// <summary>Where its schema is published. Every event of the type names it as its <c>dataschema</c>.</summary>
    public string DataSchema => $"https://lembos.dev/schemas/events/{Type}.v{Version}.json";

    /// <summary>The file its schema is exported to under <c>contracts/events/</c>.</summary>
    public string SchemaFile => $"{Type}.v{Version}.schema.json";

    /// <summary>Whether a webhook may choose it — every type but the test event, which every webhook is sent.</summary>
    public bool IsSubscribable => Family is not null;
}

/// <summary>The published event catalog: every type, its meaning and its data's record (ADR020).</summary>
/// <remarks>
/// The domain owns the names and families (<see cref="WebhookEventTypes"/>), and a webhook's subscription is checked
/// against them. What each type carries is the contract with receivers, so it is declared here beside the records.
/// </remarks>
public static class WebhookEventCatalog
{
    public static IReadOnlyList<WebhookEventDefinition> All { get; } =
    [
        // ── Workflow groups ──
        new(WebhookEventTypes.GroupAwaitingApproval, WebhookEventFamily.Workflows,
            "An instance step group's plan waits for approval.", typeof(GroupAwaitingApprovalV1)),
        new(WebhookEventTypes.GroupApproved, WebhookEventFamily.Workflows,
            "An instance step group's plan was approved, and is applied next.", typeof(GroupApprovedV1)),
        new(WebhookEventTypes.GroupRejected, WebhookEventFamily.Workflows,
            "An instance step group's plan was rejected.", typeof(GroupRejectedV1)),
        new(WebhookEventTypes.GroupStarted, WebhookEventFamily.Workflows,
            "An instance step group started to plan.", typeof(GroupStartedV1)),
        new(WebhookEventTypes.GroupSucceeded, WebhookEventFamily.Workflows,
            "An instance step group finished, and what it planned is in place.", typeof(GroupSucceededV1)),
        new(WebhookEventTypes.GroupFailed, WebhookEventFamily.Workflows,
            "An instance step group failed in a step.", typeof(GroupFailedV1)),
        new(WebhookEventTypes.GroupCancelled, WebhookEventFamily.Workflows,
            "An instance step group was stopped, with nothing left running.", typeof(GroupCancelledV1)),

        // ── Checks ──
        new(WebhookEventTypes.CheckFailed, WebhookEventFamily.Checks,
            "A target, credential or blueprint version failed its check.", typeof(CheckFailedV1)),
        new(WebhookEventTypes.CheckRecovered, WebhookEventFamily.Checks,
            "A check that had failed passes again.", typeof(CheckRecoveredV1)),

        // ── Instances ──
        new(WebhookEventTypes.InstanceDrifted, WebhookEventFamily.Instances,
            "A drift check found what stands at an instance changed outside Lembos.", typeof(InstanceDriftedV1)),
        new(WebhookEventTypes.InstanceDriftResolved, WebhookEventFamily.Instances,
            "Drift at an instance was put right, by a check that found none or a deployment.", typeof(InstanceDriftResolvedV1)),

        // ── Every webhook ──
        new(WebhookEventTypes.Verification, Family: null,
            "A test of the endpoint, sent to connect a webhook and whenever one is asked for.", typeof(WebhookVerificationV1))
    ];

    /// <summary>The types a webhook may choose, in the order a picker lists them.</summary>
    public static IReadOnlyList<WebhookEventDefinition> Subscribable { get; } = [.. All.Where(definition => definition.IsSubscribable)];

    public static WebhookEventDefinition Of(string type) =>
        All.FirstOrDefault(definition => definition.Type == type)
        ?? throw new InvalidOperationException($"'{type}' is not in the event catalog.");
}
