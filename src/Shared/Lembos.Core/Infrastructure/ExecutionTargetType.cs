namespace Lembos.Core.Infrastructure;

/// <summary>What type of thing the platform is connected to.</summary>
/// <remarks>
/// A closed set, because the Portal renders a different connection form per member and the publish check derives from
/// it whether a blueprint's tool can run here. It is not a capability: the platform can compute it, and an operator
/// could only get it wrong.
/// </remarks>
public enum ExecutionTargetType
{
    AwsAccount = 1,
    AzureSubscription = 2,
    GcpProject = 3,
    KubernetesCluster = 4,
    CloudflareAccount = 5
}
