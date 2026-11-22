using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.ExecutionTargets.Dialogs;

namespace Lembos.Portal.Components.Platform.ExecutionTargets;

/// <summary>
/// What the Portal asks for one type of target it registers: the draft its sheets edit, and the component that edits
/// it.
/// </summary>
internal sealed record TargetTypeDescriptor(string Type, Func<TargetConnectionDraft> NewDraft, Type Fields);

/// <summary>The types of target the Portal registers, found by the type a target is read with.</summary>
internal static class TargetTypes
{
    private static readonly Dictionary<string, TargetTypeDescriptor> ByType = new TargetTypeDescriptor[]
    {
        new(nameof(ExecutionTargetType.AwsAccount), () => new AwsAccountConnectionDraft(), typeof(AwsAccountConnectionFields)),
        new(nameof(ExecutionTargetType.KubernetesCluster), () => new KubernetesClusterConnectionDraft(),
            typeof(KubernetesClusterConnectionFields)),
        new(nameof(ExecutionTargetType.CloudflareAccount), () => new CloudflareAccountConnectionDraft(),
            typeof(CloudflareAccountConnectionFields)),
        new(nameof(ExecutionTargetType.AzureSubscription), () => new AzureSubscriptionConnectionDraft(),
            typeof(AzureSubscriptionConnectionFields)),
        new(nameof(ExecutionTargetType.GcpProject), () => new GcpProjectConnectionDraft(), typeof(GcpProjectConnectionFields))
    }.ToDictionary(descriptor => descriptor.Type, StringComparer.Ordinal);

    /// <summary>The type, or null for one the Portal does not register.</summary>
    public static TargetTypeDescriptor? Of(string type) => ByType.GetValueOrDefault(type);
}
