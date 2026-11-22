using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The statuses an execution target can be in, as a filter asks for them.
/// </summary>
/// <remarks>
/// Three values, not the catalogue's two, and the middle one is the reason this closed set has a name of its own.
/// Draining is not a milder Decommissioned. A draining target still runs everything already placed on it and only
/// refuses new work. A filter that joined the two would report capacity as gone while the target still carries
/// traffic. The field itself arrives as the generated <see cref="ExecutionTargetStatus"/>. What this class spells
/// is the filter argument, which stays a string (ADR008), so the names come from the enum.
/// </remarks>
public static class ExecutionTargetStatuses
{
    /// <summary>
    /// The statuses a filter offers, as an argument names them. The schema's order is the lifecycle's, which
    /// is also the order of decreasing usefulness to a reader.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = Enum.GetNames<ExecutionTargetStatus>();
}

/// <summary>The types an execution target can be, as a filter asks for them.</summary>
public static class ExecutionTargetTypes
{
    public static IReadOnlyList<string> All { get; } = Enum.GetNames<ExecutionTargetType>();

    /// <summary>
    /// A type as a reader says it: "AWS account", not <c>AwsAccount</c>. It takes the name as a filter, a generation
    /// or the enum spells it, so a target's type and the type a blueprint generates read the same.
    /// </summary>
    public static string Label(string type) => type switch
    {
        nameof(ExecutionTargetType.AwsAccount) => "AWS account",
        nameof(ExecutionTargetType.AzureSubscription) => "Azure subscription",
        nameof(ExecutionTargetType.GcpProject) => "Google Cloud project",
        nameof(ExecutionTargetType.KubernetesCluster) => "Kubernetes cluster",
        nameof(ExecutionTargetType.CloudflareAccount) => "Cloudflare account",
        _ => type
    };

    public static string Label(ExecutionTargetType type) => Label(type.ToString());
}

/// <summary>Where an execution target is, read from its type's own fields, for a line of text.</summary>
/// <remarks>
/// A target arrives as one GraphQL type per type of target (ADR011). Each has its connection's fields under its own
/// fragment, so a field that a type lacks is never there to read. For example, an account has no server. For rows
/// on a page, use <c>TargetConnectionProperties</c>.
/// </remarks>
public static class ExecutionTargetConnections
{
    /// <summary>The API server a cluster is reached at, when it names one.</summary>
    public static string? ServerOf(IExecutionTargetConnectionFields target) =>
        (target as IKubernetesClusterConnectionFields)?.ServerUrl;

    /// <summary>The namespace a cluster target covers, when it is one namespace and not the whole cluster.</summary>
    public static string? NamespaceOf(IExecutionTargetConnectionFields target) =>
        (target as IKubernetesClusterConnectionFields)?.ClusterNamespace;
}

/// <summary>How an execution target came to exist, read from its origin (ADR011).</summary>
public static class ExecutionTargetOrigins
{
    /// <summary>What built the target, and where. Null for a target that somebody registered.</summary>
    public static IGeneratedOriginFields? Generated(this IOriginFields origin) => origin as IGeneratedOriginFields;

    /// <inheritdoc cref="Generated(IOriginFields)"/>
    public static IGeneratedOriginFields? Generated(this ITargetOriginFields target) => target.Origin.Generated();

    /// <summary>
    /// Whether an environment blueprint built it. If so, it follows what the blueprint builds and is never edited by
    /// hand.
    /// </summary>
    public static bool IsGenerated(this IOriginFields origin) => origin is IGeneratedOriginFields;

    /// <inheritdoc cref="IsGenerated(IOriginFields)"/>
    public static bool IsGenerated(this ITargetOriginFields target) => target.Origin.IsGenerated();
}

/// <summary>
/// A vendor's separate clouds as a reader and a form name them, and as the server takes them: by the vendor's own
/// token.
/// </summary>
/// <remarks>
/// A cloud is not an endpoint. GovCloud, China and Azure Government are reached at their own endpoints, with every
/// check turned on. Only an emulator is pointed at an address of its own (ADR011).
/// </remarks>
public static class CloudLabels
{
    /// <summary>AWS's partitions, by the token a form sends and an ARN writes.</summary>
    public static IReadOnlyList<(string Value, string Label)> AwsPartitions { get; } =
    [
        ("aws", "AWS"),
        ("aws-us-gov", "AWS GovCloud (US)"),
        ("aws-cn", "AWS China")
    ];

    /// <summary>A partition by its token, as a form sends it and an ARN writes it.</summary>
    public static string Token(AwsPartition partition) => partition switch
    {
        AwsPartition.AwsUsGov => "aws-us-gov",
        AwsPartition.AwsCn => "aws-cn",
        _ => "aws"
    };

    public static string Of(AwsPartition partition) => partition switch
    {
        AwsPartition.Aws => "AWS (aws)",
        AwsPartition.AwsUsGov => "AWS GovCloud (US) (aws-us-gov)",
        AwsPartition.AwsCn => "AWS China (aws-cn)",
        _ => partition.ToString()
    };

    /// <summary>Azure's clouds, by the token a form sends and the provider writes.</summary>
    public static IReadOnlyList<(string Value, string Label)> AzureClouds { get; } =
    [
        ("public", "Azure"),
        ("usgovernment", "Azure Government"),
        ("china", "Azure China")
    ];

    /// <summary>A cloud by its token, as a form sends it.</summary>
    public static string Token(AzureCloud cloud) => cloud switch
    {
        AzureCloud.UsGovernment => "usgovernment",
        AzureCloud.China => "china",
        _ => "public"
    };

    public static string Of(AzureCloud cloud) => cloud switch
    {
        AzureCloud.Public => "Azure (public)",
        AzureCloud.UsGovernment => "Azure Government (usgovernment)",
        AzureCloud.China => "Azure China (china)",
        _ => cloud.ToString()
    };
}
