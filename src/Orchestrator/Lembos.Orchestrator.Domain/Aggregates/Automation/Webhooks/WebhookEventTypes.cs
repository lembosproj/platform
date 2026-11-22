namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;

/// <summary>Which part of the platform an event type tells of, and what a webhook's types are picked under.</summary>
public enum WebhookEventFamily
{
    /// <summary>Workflow groups at an instance, and a release's destination (ADR012, ADR015).</summary>
    Workflows = 1,
    Checks = 2,

    /// <summary>Drift found at a component's or a resource's instance, and drift put right (ADR005).</summary>
    Instances = 3
}

/// <summary>One type in the event catalog, and the family it is picked under.</summary>
public sealed record WebhookEventType(string Name, WebhookEventFamily Family);

/// <summary>The event types a webhook can subscribe to: the catalog the platform publishes (ADR020).</summary>
/// <remarks>
/// Names rather than an enum, because each is the CloudEvents <c>type</c> a receiver switches on: the string is the
/// contract. The set is still closed, so a name it does not know is a mistake rather than a type to wait for.
/// </remarks>
public static class WebhookEventTypes
{
    private const string Prefix = "dev.lembos.";

    // ── Workflows: an instance step group's plan, approval and apply ──
    public const string GroupAwaitingApproval = Prefix + "workflow.group.awaiting-approval";
    public const string GroupApproved = Prefix + "workflow.group.approved";
    public const string GroupRejected = Prefix + "workflow.group.rejected";
    public const string GroupStarted = Prefix + "workflow.group.started";
    public const string GroupSucceeded = Prefix + "workflow.group.succeeded";
    public const string GroupFailed = Prefix + "workflow.group.failed";
    public const string GroupCancelled = Prefix + "workflow.group.cancelled";

    // ── Checks ──
    public const string CheckFailed = Prefix + "check.failed";
    public const string CheckRecovered = Prefix + "check.recovered";

    // ── Instances: what stands at a placement ──
    public const string InstanceDrifted = Prefix + "instance.drifted";
    public const string InstanceDriftResolved = Prefix + "instance.drift-resolved";

    /// <summary>The test event, which proves an endpoint answers. Every webhook is sent it; none subscribes.</summary>
    public const string Verification = Prefix + "webhook.verification";

    /// <summary>Every type a webhook may subscribe to, in the order a picker lists them.</summary>
    public static IReadOnlyList<WebhookEventType> Subscribable { get; } =
    [
        new(GroupAwaitingApproval, WebhookEventFamily.Workflows),
        new(GroupApproved, WebhookEventFamily.Workflows),
        new(GroupRejected, WebhookEventFamily.Workflows),
        new(GroupStarted, WebhookEventFamily.Workflows),
        new(GroupSucceeded, WebhookEventFamily.Workflows),
        new(GroupFailed, WebhookEventFamily.Workflows),
        new(GroupCancelled, WebhookEventFamily.Workflows),
        new(CheckFailed, WebhookEventFamily.Checks),
        new(CheckRecovered, WebhookEventFamily.Checks),
        new(InstanceDrifted, WebhookEventFamily.Instances),
        new(InstanceDriftResolved, WebhookEventFamily.Instances)
    ];

    public static bool IsSubscribable(string name) => Subscribable.Any(type => type.Name == name);

    /// <summary>
    /// Whether a webhook's narrowing applies to the type: a workflow group's or an instance's type. A check has neither
    /// an environment nor a subject, so it is never narrowed (ADR020).
    /// </summary>
    public static bool IsNarrowable(string name) =>
        Subscribable.Any(type => type.Name == name && type.Family is WebhookEventFamily.Workflows or WebhookEventFamily.Instances);
}
