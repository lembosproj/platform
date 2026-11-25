namespace Lembos.Core.Infrastructure;

/// <summary>
/// The Terraform and OpenTofu providers the platform configures, by registry source, and the type of target each is
/// configured from (ADR011).
/// </summary>
/// <remarks>
/// A closed set, like the target types. A provider that a module declares and that is in neither list needs a
/// credential that no target can give, so a version that declares it is not published.
/// </remarks>
public static class TerraformProviderSources
{
    private static readonly IReadOnlyDictionary<string, ExecutionTargetType> Configured =
        new Dictionary<string, ExecutionTargetType>(StringComparer.Ordinal)
        {
            ["hashicorp/aws"] = ExecutionTargetType.AwsAccount,
            ["hashicorp/awscc"] = ExecutionTargetType.AwsAccount,
            ["hashicorp/azurerm"] = ExecutionTargetType.AzureSubscription,
            ["azure/azapi"] = ExecutionTargetType.AzureSubscription,
            ["hashicorp/azuread"] = ExecutionTargetType.AzureSubscription,
            ["hashicorp/google"] = ExecutionTargetType.GcpProject,
            ["hashicorp/google-beta"] = ExecutionTargetType.GcpProject,
            ["hashicorp/kubernetes"] = ExecutionTargetType.KubernetesCluster,
            ["hashicorp/helm"] = ExecutionTargetType.KubernetesCluster,
            ["cloudflare/cloudflare"] = ExecutionTargetType.CloudflareAccount
        };

    /// <summary>
    /// Providers that make resources taking tags and have no tags for every resource, so the instance's marks reach
    /// what they make only through the module's own inputs (ADR005).
    /// </summary>
    private static readonly IReadOnlySet<string> Untagged = new HashSet<string>(StringComparer.Ordinal) { "hashicorp/azurerm" };

    /// <summary>
    /// Whether what a provider makes carries the instance's marks only where its module passes them on: true for
    /// <c>azurerm</c>, which takes no provider-wide tags.
    /// </summary>
    public static bool MarksOnlyThroughTheModule(string source) => Untagged.Contains(Normalize(source));

    /// <summary>
    /// Providers that reach nothing outside the tool step, so they are configured from no target at all.
    /// </summary>
    private static readonly IReadOnlySet<string> Credentialless = new HashSet<string>(StringComparer.Ordinal)
    {
        "hashicorp/random", "hashicorp/null", "hashicorp/time", "hashicorp/tls", "hashicorp/local",
        "hashicorp/archive", "hashicorp/http", "hashicorp/external", "hashicorp/cloudinit"
    };

    /// <summary>
    /// A source as one name: <c>registry.terraform.io/hashicorp/aws</c>, <c>registry.opentofu.org/hashicorp/aws</c>,
    /// <c>hashicorp/aws</c> and the bare <c>aws</c> all become <c>hashicorp/aws</c>, lower-cased as registries compare
    /// them. Another registry's source is kept whole, and nothing here knows it.
    /// </summary>
    public static string Normalize(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var parts = source.Trim().ToLowerInvariant().Split('/');

        return parts switch
        {
            [var type] => $"hashicorp/{type}",
            [var ns, var type] => $"{ns}/{type}",
            ["registry.terraform.io" or "registry.opentofu.org", var ns, var type] => $"{ns}/{type}",
            _ => string.Join('/', parts)
        };
    }

    /// <summary>
    /// The type of target a provider is configured from. Null for one that takes none, or that is unknown.
    /// </summary>
    public static ExecutionTargetType? TargetTypeOf(string source) =>
        Configured.TryGetValue(Normalize(source), out var type) ? type : null;

    public static bool TakesNoCredential(string source) => Credentialless.Contains(Normalize(source));

    /// <summary>Every source the platform configures from a target, as a refusal lists them.</summary>
    public static string ConfiguredSources => string.Join(", ", Configured.Keys.Order(StringComparer.Ordinal));
}
