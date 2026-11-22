namespace Lembos.Orchestrator.Domain.Aggregates.Delivery;

/// <summary>
/// Canonical kebab-case type identifiers for the Delivery aggregates, as they appear in
/// <see cref="SeedWork.EntityRef.Type"/> and <see cref="SeedWork.IDomainEvent.EntityType"/>. They reach stored refs,
/// audit entries and the API, so they are declared once.
/// </summary>
public static class DeliveryEntityTypes
{
    public const string Environment = "environment";
    public const string EnvironmentVersion = "environment-version";
    public const string EnvironmentInstance = "environment-instance";
    public const string PlacementRule = "placement-rule";
    public const string WorkloadInstance = "workload-instance";
    public const string InstanceSpec = "instance-spec";
    public const string InstanceSpecVersion = "instance-spec-version";
    public const string StateFile = "state-file";
}
