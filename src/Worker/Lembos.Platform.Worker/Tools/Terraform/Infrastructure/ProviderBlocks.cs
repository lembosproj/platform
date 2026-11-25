using System.Text;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// One provider configuration that a step's root module writes for its module. There is one record per provider, and
/// each holds only what its block says (ADR011).
/// </summary>
/// <remarks>
/// <b>No block reads a secret from where another could.</b> Each points at the file its own session was written to,
/// so two blocks for two accounts never fall back to one set of credentials, and a key never reaches a literal, a
/// variable or the plan the policy engine reads.
/// </remarks>
internal abstract record ProviderBlock(string LocalName, string? Alias)
{
    /// <summary>The name a module's providers map uses for it, such as <c>aws.network</c>.</summary>
    public string Reference => Alias is null ? LocalName : $"{LocalName}.{Alias}";

    /// <summary>
    /// Its registry source, when it is not HashiCorp's. A block with no source is read as <c>hashicorp/{LocalName}</c>,
    /// which would not be the provider the module asks for.
    /// </summary>
    public virtual string? Source => null;

    public string Render()
    {
        var writer = new StringBuilder().AppendLine($"provider \"{LocalName}\" {{");

        if (Alias is not null)
            writer.AppendLine($"  alias = \"{Alias}\"");

        WriteSettings(writer);
        return writer.AppendLine("}").ToString();
    }

    protected abstract void WriteSettings(StringBuilder writer);

    /// <summary>A path as HCL reads it: forward slashes, quoted.</summary>
    protected static string Quoted(string path) => $"\"{path.Replace('\\', '/').Replace("\"", "\\\"")}\"";

    /// <summary>A map of strings as an attribute, its keys quoted and its values aligned.</summary>
    protected static void WriteMap(
        StringBuilder writer,
        string attribute,
        IReadOnlyList<KeyValuePair<string, string>> entries,
        string indent = "  ")
    {
        var width = entries.Max(entry => entry.Key.Length) + 2;

        writer.AppendLine($"{indent}{attribute} = {{");

        foreach (var (key, value) in entries)
            writer.AppendLine($"{indent}  {$"\"{key}\"".PadRight(width)} = \"{value}\"");

        writer.AppendLine($"{indent}}}");
    }
}

/// <summary>
/// An AWS account: its region, the profile its session was written under, an emulator's endpoints, and the tags every
/// resource it makes carries.
/// </summary>
/// <param name="Profile">
/// The section of the step's credentials file that holds its session, or null for an ambient identity.
/// </param>
/// <param name="DefaultTags">
/// The instance's marks (<c>lembos:instance</c>, <c>lembos:instance-type</c>), written through the provider's
/// <c>default_tags</c>, so a module carries them without asking anything of its author. A tag that the module sets
/// itself wins.
/// </param>
internal sealed record AwsProviderBlock(
    string? Alias,
    string Region,
    string? Profile,
    string? CredentialsFile,
    string? EmulatorUrl,
    bool UsePathStyle,
    IReadOnlyList<KeyValuePair<string, string>>? DefaultTags = null) : ProviderBlock("aws", Alias)
{
    /// <summary>
    /// Every AWS service a published module reaches, pointed at the emulator when there is one.
    /// </summary>
    /// <remarks>
    /// Written out rather than derived, because the provider only accepts endpoints it knows. A service missing from
    /// this list silently resolves to real AWS. With credentials that happen to be valid, that is the one failure that
    /// is worth keeping a list to avoid.
    /// </remarks>
    private static readonly string[] Endpoints =
    [
        "s3", "dynamodb", "sts", "iam", "ec2", "eks", "elbv2", "elb", "route53",
        "rds", "elasticache", "lambda", "secretsmanager", "cloudfront", "es",
        "autoscaling", "cloudwatch", "cloudwatchlogs", "kms", "sns", "sqs", "kafka"
    ];

    protected override void WriteSettings(StringBuilder writer)
    {
        writer.AppendLine($"  region = \"{Region}\"");

        if (Profile is not null && CredentialsFile is not null)
        {
            writer.AppendLine($"  shared_credentials_files = [{Quoted(CredentialsFile)}]");
            writer.AppendLine($"  profile                  = \"{Profile}\"");
        }

        if (DefaultTags is { Count: > 0 } tags)
        {
            writer.AppendLine();
            writer.AppendLine("  default_tags {");
            WriteMap(writer, "tags", tags, indent: "    ");
            writer.AppendLine("  }");
        }

        if (EmulatorUrl is null)
            return;

        writer.AppendLine();
        writer.AppendLine("  # Every check that would call out to a real account, turned off — and every");
        writer.AppendLine("  # service pointed at the emulator.");
        writer.AppendLine("  skip_credentials_validation = true");
        writer.AppendLine("  skip_metadata_api_check     = true");
        writer.AppendLine("  skip_region_validation      = true");
        writer.AppendLine("  skip_requesting_account_id  = true");

        if (UsePathStyle)
            writer.AppendLine("  s3_use_path_style           = true");

        writer.AppendLine();
        writer.AppendLine("  endpoints {");

        foreach (var service in Endpoints)
            writer.AppendLine($"    {service,-15}= \"{EmulatorUrl}\"");

        writer.AppendLine("  }");
    }
}

/// <summary>A Cloudflare account, by the token its session was written to.</summary>
/// <remarks>
/// The block names no account, because the provider takes none. Each resource names the account or zone it is in. The
/// token is read with <c>file()</c>, because the provider has no attribute that takes a path, and it is trimmed of the
/// line end a file may carry.
/// </remarks>
internal sealed record CloudflareProviderBlock(string? Alias, string TokenFile) : ProviderBlock("cloudflare", Alias)
{
    public override string Source => "cloudflare/cloudflare";

    protected override void WriteSettings(StringBuilder writer) =>
        writer.AppendLine($"  api_token = trimspace(file({Quoted(TokenFile)}))");
}

/// <summary>
/// An Azure subscription, for one of the three providers that sign in to it in the same way: <c>azurerm</c>,
/// <c>azapi</c> and <c>azuread</c>. It signs in as a service principal, with its secret read from the file its session
/// was written to, or as the managed identity the worker carries.
/// </summary>
/// <remarks>
/// <c>azapi</c> has no attribute that takes a secret's path, so it reads the file with <c>file()</c>. An emulator is
/// set as <c>azurerm</c>'s <c>metadata_host</c> and as <c>azapi</c>'s <c>endpoint</c>. It emulates no Microsoft Graph,
/// so <c>azuread</c> is refused against an emulator, where its block is made.
/// <para>
/// The instance's marks are <c>azapi</c>'s <c>default_tags</c>. <c>azapi</c> gives them only to a resource that sets no
/// tags of its own, and merges nothing into one that does. <c>azurerm</c> and <c>azuread</c> take no provider-wide
/// tags, so an <c>azurerm</c> module reads the marks as <c>instance.marks</c> instead (ADR005).
/// </para>
/// </remarks>
/// <param name="SecretFile">The service principal's secret; null for a managed identity.</param>
/// <param name="OnAksWorkloadIdentity">
/// For a managed identity: whether the worker reaches it through AKS's federation.
/// </param>
/// <param name="DefaultTags">The instance's marks, written only for <c>azapi</c>.</param>
internal sealed record AzureProviderBlock(
    string LocalName,
    string? Alias,
    string SubscriptionId,
    string Cloud,
    string? EmulatorUrl,
    string? TenantId,
    string? ClientId,
    string? SecretFile,
    bool OnAksWorkloadIdentity,
    IReadOnlyList<KeyValuePair<string, string>>? DefaultTags = null) : ProviderBlock(LocalName, Alias)
{
    public override string? Source => LocalName == "azapi" ? "azure/azapi" : null;

    protected override void WriteSettings(StringBuilder writer)
    {
        if (LocalName == "azurerm")
            writer.AppendLine("  features {}");

        if (LocalName != "azuread")
            writer.AppendLine($"  subscription_id = \"{SubscriptionId}\"");

        if (TenantId is not null)
            writer.AppendLine($"  tenant_id       = \"{TenantId}\"");

        if (ClientId is not null)
            writer.AppendLine($"  client_id       = \"{ClientId}\"");

        if (SecretFile is not null)
        {
            writer.AppendLine(LocalName == "azapi"
                ? $"  client_secret   = trimspace(file({Quoted(SecretFile)}))"
                : $"  client_secret_file_path = {Quoted(SecretFile)}");
        }
        else
        {
            writer.AppendLine(OnAksWorkloadIdentity ? "  use_aks_workload_identity = true" : "  use_msi = true");
        }

        writer.AppendLine("  use_cli         = false");

        if (EmulatorUrl is { } emulator)
            WriteEmulator(writer, emulator);
        // azuread names the public cloud "global"; it is the default, so it is left unsaid.
        else if (LocalName != "azuread" || Cloud != "public")
            writer.AppendLine($"  environment     = \"{Cloud}\"");

        if (LocalName == "azapi" && DefaultTags is { Count: > 0 } tags)
        {
            writer.AppendLine();
            WriteMap(writer, "default_tags", tags);
        }
    }

    private void WriteEmulator(StringBuilder writer, string emulator)
    {
        var uri = new Uri(emulator);

        if (LocalName == "azapi")
        {
            writer.AppendLine();
            writer.AppendLine("  endpoint {");
            writer.AppendLine($"    resource_manager_endpoint       = \"{emulator.TrimEnd('/')}/\"");
            writer.AppendLine($"    active_directory_authority_host = \"{emulator.TrimEnd('/')}/\"");
            writer.AppendLine("  }");
            return;
        }

        // The emulator describes its own cloud at /metadata/endpoints, which azurerm reads over HTTPS.
        writer.AppendLine($"  metadata_host   = \"{uri.Authority}\"");
    }
}

/// <summary>
/// A GCP project, for one of the two providers that reach it in the same way: <c>google</c> and <c>google-beta</c>. It
/// signs in with the token the Orchestrator minted, read from the file its session was written to, or as the worker's
/// own Google identity, which the provider finds the standard way.
/// </summary>
/// <remarks>
/// The provider takes the token as it is and cannot renew it, so a step lasts no longer than its token (ADR011). It has
/// no attribute that takes the token's path, so it reads the file with <c>file()</c>. A sovereign cloud is set as
/// <c>universe_domain</c>. An emulator is set as every service's custom endpoint. The instance's marks reach every
/// resource through <c>default_labels</c>, whose keys may not contain <c>:</c>. A label that the module sets itself
/// wins.
/// </remarks>
/// <param name="Region">
/// The region its entry pins, or else the slot's region. It is null when neither names one.
/// </param>
/// <param name="TokenFile">The minted token; null for the worker's own identity.</param>
internal sealed record GoogleProviderBlock(
    string LocalName,
    string? Alias,
    string ProjectId,
    string? Region,
    string UniverseDomain,
    string? EmulatorUrl,
    string? TokenFile,
    IReadOnlyList<KeyValuePair<string, string>>? DefaultLabels = null) : ProviderBlock(LocalName, Alias)
{
    /// <summary>
    /// Every Google service the emulator serves, by the provider's field for it and the version path that the
    /// provider's own address for it ends in.
    /// </summary>
    /// <remarks>
    /// Written out, as an AWS emulator's endpoints are, because a service missing from this list resolves to Google
    /// itself. <c>google-beta</c> reads the same fields, so its beta resources are sent the same version paths.
    /// </remarks>
    private static readonly (string Field, string Path)[] Endpoints =
    [
        ("storage_custom_endpoint", "storage/v1/"),
        ("compute_custom_endpoint", "compute/v1/"),
        ("container_custom_endpoint", "v1/"),
        ("pubsub_custom_endpoint", "v1/"),
        ("secret_manager_custom_endpoint", "v1/"),
        ("resource_manager_custom_endpoint", "v1/"),
        ("cloud_resource_manager_custom_endpoint", "v1/"),
        ("resource_manager_v3_custom_endpoint", "v3/"),
        ("iam_custom_endpoint", "v1/"),
        ("iam_beta_custom_endpoint", "v1/"),
        ("iam_credentials_custom_endpoint", "v1/"),
        ("kms_custom_endpoint", "v1/"),
        ("logging_custom_endpoint", "v2/"),
        ("monitoring_custom_endpoint", ""),
        ("firestore_custom_endpoint", "v1/"),
        ("big_query_custom_endpoint", "bigquery/v2/"),
        ("service_usage_custom_endpoint", "v1/"),
        ("cloud_tasks_custom_endpoint", "v2/"),
        ("cloud_scheduler_custom_endpoint", "v1/"),
        ("cloud_run_v2_custom_endpoint", "v2/"),
        ("cloudfunctions2_custom_endpoint", "v2/"),
        ("sql_custom_endpoint", "sql/v1beta4/"),
        ("eventarc_custom_endpoint", "v1/"),
        ("cloud_billing_custom_endpoint", "v1/"),
        ("billing_budgets_custom_endpoint", "v1/"),
        ("managed_kafka_custom_endpoint", "v1/"),
        ("identity_platform_custom_endpoint", "v2/")
    ];

    protected override void WriteSettings(StringBuilder writer)
    {
        writer.AppendLine($"  project      = \"{ProjectId}\"");

        if (Region is not null)
            writer.AppendLine($"  region       = \"{Region}\"");

        if (TokenFile is not null)
            writer.AppendLine($"  access_token = trimspace(file({Quoted(TokenFile)}))");

        if (EmulatorUrl is null && UniverseDomain != GoogleUniverse)
            writer.AppendLine($"  universe_domain = \"{UniverseDomain}\"");

        if (DefaultLabels is { Count: > 0 } labels)
        {
            writer.AppendLine();
            WriteMap(writer, "default_labels", labels);
        }

        if (EmulatorUrl is not { } emulator)
            return;

        var root = emulator.TrimEnd('/');
        var width = Endpoints.Max(endpoint => endpoint.Field.Length);

        writer.AppendLine();
        writer.AppendLine("  # Every service pointed at the emulator, so nothing reaches Google itself.");

        foreach (var (field, path) in Endpoints)
            writer.AppendLine($"  {field.PadRight(width)} = \"{root}/{path}\"");
    }

    /// <summary>Google's own universe, which a provider is in unless it says another.</summary>
    private const string GoogleUniverse = "googleapis.com";
}

/// <summary>A cluster, by the kubeconfig its session was written to.</summary>
internal sealed record KubernetesProviderBlock(string? Alias, string ConfigPath) : ProviderBlock("kubernetes", Alias)
{
    protected override void WriteSettings(StringBuilder writer) =>
        writer.AppendLine($"  config_path = {Quoted(ConfigPath)}");
}

/// <summary>
/// A cluster for Helm, by the kubeconfig in <c>KUBE_CONFIG_PATH</c>. It is the one way of pointing Helm's provider at a
/// cluster that every version reads in the same way, although their block syntax differs.
/// </summary>
internal sealed record HelmProviderBlock(string? Alias) : ProviderBlock("helm", Alias)
{
    protected override void WriteSettings(StringBuilder writer)
    {
    }
}
