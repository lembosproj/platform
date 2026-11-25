using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// What follows from a target's type (ADR011): the provider its provider block is written against, whether that
/// provider takes a region, and the ways the platform may authenticate to it.
/// </summary>
/// <remarks>
/// One record per type, not a switch per question. A new type is one row here, and the Portal reads the same rows
/// through <c>executionTargetTypes</c>.
/// </remarks>
/// <param name="Provider">
/// The provider token a module's provider block is written against, and that an environment's keys name.
/// </param>
/// <param name="TakesRegion">
/// Whether its provider configuration takes a region. An AWS or GCP provider is configured for one. An Azure or
/// Cloudflare provider and a cluster are not, and their resources say where they go.
/// </param>
/// <param name="Methods">The ways to authenticate to it, in the order they are offered.</param>
public sealed record ExecutionTargetTypeRules(
    ExecutionTargetType Type,
    string Provider,
    bool TakesRegion,
    IReadOnlyList<CredentialMethod> Methods)
{
    public static IReadOnlyList<ExecutionTargetTypeRules> All { get; } =
    [
        new(ExecutionTargetType.AwsAccount, "aws", TakesRegion: true,
            [CredentialMethod.AwsStaticKeys, CredentialMethod.AwsAssumeRole, CredentialMethod.AwsAmbient]),
        new(ExecutionTargetType.AzureSubscription, "azure", TakesRegion: false,
            [CredentialMethod.AzureServicePrincipal, CredentialMethod.AzureAmbient]),
        new(ExecutionTargetType.GcpProject, "gcp", TakesRegion: true,
            [CredentialMethod.GcpServiceAccountKey, CredentialMethod.GcpImpersonation, CredentialMethod.GcpAmbient]),
        new(ExecutionTargetType.KubernetesCluster, "kubernetes", TakesRegion: false,
            [CredentialMethod.KubeConfig, CredentialMethod.KubeServiceAccountToken, CredentialMethod.KubeClientCertificate,
             CredentialMethod.EksIamTokenExchange, CredentialMethod.AksEntraTokenExchange,
             CredentialMethod.AksAdminCredentialExchange]),
        new(ExecutionTargetType.CloudflareAccount, "cloudflare", TakesRegion: false, [CredentialMethod.CloudflareApiToken])
    ];

    /// <summary>Every provider token a target serves, as an environment's keys write them.</summary>
    public static IReadOnlyList<string> Providers { get; } = [.. All.Select(rules => rules.Provider)];

    public static ExecutionTargetTypeRules Of(ExecutionTargetType type) =>
        All.FirstOrDefault(rules => rules.Type == type)
        ?? throw new OrchestratorDomainException($"Invalid execution target type '{type}'.");

    /// <summary>
    /// The rules of the type whose provider token is <paramref name="provider"/>. Null for a token no target serves.
    /// </summary>
    public static ExecutionTargetTypeRules? ForProvider(string? provider) =>
        All.FirstOrDefault(rules => string.Equals(rules.Provider, provider?.Trim(), StringComparison.OrdinalIgnoreCase));

    public bool Allows(CredentialMethod method) => Methods.Contains(method);
}

/// <summary>
/// What follows from a way of authenticating to a target (ADR011): whether it holds a credential of its own or
/// exchanges its parent's, and, for an exchange, the parent's type and what a target generated with it is given.
/// </summary>
/// <param name="ExchangesFrom">
/// The type of target whose credential it exchanges for access, as an EKS cluster's token is minted with its
/// account's keys. Null for a method that holds a credential of its own.
/// </param>
/// <param name="GeneratedFields">
/// The connection fields, by their <see cref="ConnectionFields"/> names, that a target generated with it is given.
/// A blueprint's target generation maps exactly these. None for a method that holds a credential, because such a
/// target is registered by hand.
/// </param>
public sealed record CredentialMethodRules(
    CredentialMethod Method,
    ExecutionTargetType? ExchangesFrom,
    IReadOnlyList<string> GeneratedFields)
{
    /// <summary>Every method's rules, in the method's order. Every method but an exchange holds a credential.</summary>
    public static IReadOnlyList<CredentialMethodRules> All { get; } =
    [
        .. Enum.GetValues<CredentialMethod>().Select(method => method switch
        {
            CredentialMethod.EksIamTokenExchange => new CredentialMethodRules(
                method, ExecutionTargetType.AwsAccount,
                [ConnectionFields.ServerUrl, ConnectionFields.CertificateAuthority, ConnectionFields.ClusterName,
                 ConnectionFields.Region, ConnectionFields.Namespace]),
            CredentialMethod.AksEntraTokenExchange or CredentialMethod.AksAdminCredentialExchange => new CredentialMethodRules(
                method, ExecutionTargetType.AzureSubscription,
                [ConnectionFields.ServerUrl, ConnectionFields.CertificateAuthority, ConnectionFields.ClusterName,
                 ConnectionFields.ResourceGroup, ConnectionFields.Namespace]),
            _ => new CredentialMethodRules(method, ExchangesFrom: null, GeneratedFields: [])
        })
    ];

    public static CredentialMethodRules Of(CredentialMethod method) =>
        All.FirstOrDefault(rules => rules.Method == method)
        ?? throw new OrchestratorDomainException($"Invalid credential method '{method}'.");

    public bool IsExchange => ExchangesFrom is not null;
}

/// <summary>The names a target generation maps, which are the connection's own fields.</summary>
public static class ConnectionFields
{
    public const string ServerUrl = "serverUrl";
    public const string CertificateAuthority = "certificateAuthority";
    public const string ClusterName = "clusterName";
    public const string Region = "region";
    public const string ResourceGroup = "resourceGroup";
    public const string Namespace = "namespace";
}
