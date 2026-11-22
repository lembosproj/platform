namespace Lembos.Orchestrator.Domain.Aggregates.Automation;

/// <summary>
/// The kebab-case type names of the Automation aggregates, as <see cref="SeedWork.EntityRef.Type"/> and
/// <see cref="SeedWork.IDomainEvent.EntityType"/> carry them.
/// </summary>
public static class AutomationEntityTypes
{
    public const string Workflow = "workflow";

    public const string GroupExecution = "group-execution";

    public const string Webhook = "webhook";

    public const string WebhookDelivery = "webhook-delivery";
}
