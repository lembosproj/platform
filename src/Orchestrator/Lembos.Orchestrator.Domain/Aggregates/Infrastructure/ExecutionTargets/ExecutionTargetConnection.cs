using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// Where the target is, apart from how the platform proves who it is there. There is one record per
/// <see cref="ExecutionTargetType"/>, with only the fields that type has, stored as columns of the target's row.
/// </summary>
/// <remarks>
/// It is split from the credential, so that rotating a key cannot silently change which account is written to. A
/// record per type means a field that another type reads cannot be set, shown or carried along by an edit (ADR011).
/// </remarks>
public abstract record ExecutionTargetConnection
{
    private protected ExecutionTargetConnection(string? emulatorUrl) =>
        EmulatorUrl = ValidateUrl(emulatorUrl, nameof(EmulatorUrl));

    public abstract ExecutionTargetType Type { get; }

    /// <summary>The provider token a module's provider block is written against.</summary>
    public string Provider => ExecutionTargetTypeRules.Of(Type).Provider;

    /// <summary>
    /// Which of its vendor's separate clouds it is in, as the vendor writes it: an AWS partition, an Azure cloud or a
    /// GCP universe. Null for a type of target that has only one cloud.
    /// </summary>
    public virtual string? CloudName => null;

    /// <summary>Where an emulator of the provider listens. Null for the provider itself.</summary>
    /// <remarks>
    /// The one thing that turns checks off. A value here points every client at the emulator, with validation and TLS
    /// verification off. A cloud that is not the default one is a <see cref="CloudName"/>, not an emulator (ADR011).
    /// </remarks>
    public string? EmulatorUrl { get; }

    public bool IsEmulated => EmulatorUrl is not null;

    /// <summary>
    /// Whether <paramref name="other"/> names the same place: the same account, subscription or project, or the same
    /// cluster and namespace. Other fields may differ, such as the emulator it is reached through or the CA it trusts.
    /// </summary>
    public bool NamesSamePlaceAs(ExecutionTargetConnection other) => Type == other.Type && Equals(Place, other.Place);

    private protected abstract object Place { get; }

    /// <summary>
    /// Its values by <see cref="ConnectionFields"/> name, to check a generated target for every field its type and
    /// method need (<see cref="CredentialMethodRules.GeneratedFields"/>).
    /// </summary>
    public virtual IReadOnlyDictionary<string, string> Fields => new Dictionary<string, string>();

    /// <summary>
    /// The connection <paramref name="type"/> takes, from flat fields as the API and the store give them. Fields that
    /// another type reads are ignored.
    /// </summary>
    /// <param name="accountId">The AWS account, Azure subscription, GCP project or Cloudflare account.</param>
    /// <param name="cloud">
    /// Which of the vendor's clouds: an AWS partition (<c>aws-us-gov</c>), an Azure cloud (<c>usgovernment</c>), a GCP
    /// universe's domain. Its default cloud when empty.
    /// </param>
    /// <param name="clusterName">
    /// An EKS or AKS cluster's name, which an exchange is made for. An EKS cluster's is given with its region, an AKS
    /// cluster's with its resource group.
    /// </param>
    public static ExecutionTargetConnection For(
        ExecutionTargetType type,
        string? accountId = null,
        string? emulatorUrl = null,
        string? serverUrl = null,
        string? certificateAuthority = null,
        bool usePathStyle = false,
        string? clusterName = null,
        string? region = null,
        string? @namespace = null,
        string? cloud = null,
        string? resourceGroup = null) => type switch
        {
            ExecutionTargetType.AwsAccount => new AwsAccountConnection(
                accountId, ParsePartition(cloud), emulatorUrl, usePathStyle),
            ExecutionTargetType.AzureSubscription => new AzureSubscriptionConnection(
                accountId, ParseAzureCloud(cloud), emulatorUrl),
            ExecutionTargetType.GcpProject => new GcpProjectConnection(accountId, cloud, emulatorUrl),
            ExecutionTargetType.KubernetesCluster => new KubernetesClusterConnection(
                serverUrl, certificateAuthority, @namespace, emulatorUrl, EksCluster.From(clusterName, region),
                AksCluster.From(clusterName, resourceGroup)),
            ExecutionTargetType.CloudflareAccount => new CloudflareAccountConnection(accountId),
            _ => throw new OrchestratorDomainException($"Invalid execution target type '{type}'.")
        };

    private static AwsPartition ParsePartition(string? cloud) =>
        string.IsNullOrWhiteSpace(cloud)
            ? AwsPartition.Aws
            : AwsPartitions.TryParse(cloud, out var partition)
                ? partition
                : throw new OrchestratorDomainException(
                    $"'{cloud}' is not an AWS partition. Expected one of: {AwsPartitions.Accepted}.");

    private static AzureCloud ParseAzureCloud(string? cloud) =>
        string.IsNullOrWhiteSpace(cloud)
            ? AzureCloud.Public
            : AzureClouds.TryParse(cloud, out var parsed)
                ? parsed
                : throw new OrchestratorDomainException(
                    $"'{cloud}' is not an Azure cloud. Expected one of: {AzureClouds.Accepted}.");

    protected static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    protected static string? ValidateUrl(string? value, string member)
    {
        value = Normalize(value);

        if (value is null)
            return null;

        // Checked here rather than where it is used, because the first honest moment to refuse a
        // malformed endpoint is when somebody types it — not halfway through a provision.
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new OrchestratorDomainException(
                $"{member} must be an absolute http or https URL, but was '{value}'.");
        }

        return value;
    }
}

// ── Accounts ──

/// <summary>An AWS account in its partition, and the emulator in its place when there is one.</summary>
public sealed record AwsAccountConnection : ExecutionTargetConnection
{
    public AwsAccountConnection(
        string? accountId = null,
        AwsPartition partition = AwsPartition.Aws,
        string? emulatorUrl = null,
        bool usePathStyle = false)
        : base(emulatorUrl)
    {
        if (!Enum.IsDefined(partition))
            throw new OrchestratorDomainException($"Invalid AWS partition '{partition}'.");

        AccountId = Normalize(accountId);
        Partition = partition;
        UsePathStyle = usePathStyle;
    }

    /// <remarks>
    /// Recorded so a tool step can check that it reached the account it meant to. An assumed role resolves to exactly
    /// one account, and the two are compared before anything is provisioned there.
    /// </remarks>
    public string? AccountId { get; }

    public AwsPartition Partition { get; }

    private protected override object Place => (AccountId, Partition);

    /// <summary>Whether S3 addressing must be path-style, as every emulator requires.</summary>
    public bool UsePathStyle { get; }

    public override string CloudName => Partition.Token();

    public override ExecutionTargetType Type => ExecutionTargetType.AwsAccount;

    public override string ToString() => EmulatorUrl ?? AccountId ?? "default";
}

public sealed record AzureSubscriptionConnection : ExecutionTargetConnection
{
    public AzureSubscriptionConnection(
        string? subscriptionId,
        AzureCloud cloud = AzureCloud.Public,
        string? emulatorUrl = null)
        : base(emulatorUrl)
    {
        if (!Enum.IsDefined(cloud))
            throw new OrchestratorDomainException($"Invalid Azure cloud '{cloud}'.");

        SubscriptionId = Normalize(subscriptionId) is { } given && Guid.TryParse(given, out var id)
            ? id.ToString()
            : throw new OrchestratorDomainException(
                "An Azure subscription target needs the subscription's id: a GUID, as the subscription's Overview page "
                + "shows it.");
        Cloud = cloud;
    }

    /// <summary>Given to its provider block. Every resource a module builds through it lands in it.</summary>
    public string SubscriptionId { get; }

    public AzureCloud Cloud { get; }

    private protected override object Place => (SubscriptionId, Cloud);

    public override string CloudName => Cloud.Token();

    public override ExecutionTargetType Type => ExecutionTargetType.AzureSubscription;

    public override string ToString() => EmulatorUrl ?? SubscriptionId;
}

public sealed record GcpProjectConnection : ExecutionTargetConnection
{
    public GcpProjectConnection(string? projectId, string? universeDomain = null, string? emulatorUrl = null)
        : base(emulatorUrl)
    {
        ProjectId = ProjectIdOf(Normalize(projectId) ?? throw new OrchestratorDomainException(
            "A GCP project target needs the project's id, as the console's project picker shows it."));
        UniverseDomain = GcpUniverse.Of(universeDomain);
    }

    /// <summary>Given to its provider block. Every resource a module builds through it lands in it.</summary>
    public string ProjectId { get; }

    /// <summary>The domain the universe's APIs are served under: the provider's <c>universe_domain</c>.</summary>
    public string UniverseDomain { get; }

    public override string CloudName => UniverseDomain;

    private protected override object Place => (ProjectId, UniverseDomain);

    public override ExecutionTargetType Type => ExecutionTargetType.GcpProject;

    public override string ToString() => EmulatorUrl ?? ProjectId;

    /// <summary>
    /// A project id as Google allows one: 6 to 30 lowercase letters, digits and hyphens, starting with a letter and not
    /// ending with a hyphen. It is not the project's number, nor its name, which a person may change.
    /// </summary>
    private static string ProjectIdOf(string given)
    {
        var id = given.ToLowerInvariant();

        return id.Length is >= 6 and <= 30 && char.IsAsciiLetterLower(id[0]) && id[^1] != '-'
               && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
            ? id
            : throw new OrchestratorDomainException(
                $"'{given}' is not a project id. One is 6 to 30 lowercase letters, digits and hyphens, starting with a "
                + "letter, such as acme-prod — the id, not the project's name or number.");
    }
}

/// <summary>
/// A Cloudflare account. Its provider takes no region, because a zone, a Worker or a tunnel says where it goes.
/// </summary>
/// <remarks>There is no emulator of Cloudflare, so a connection is always to Cloudflare itself.</remarks>
public sealed record CloudflareAccountConnection : ExecutionTargetConnection
{
    public CloudflareAccountConnection(string? accountId)
        : base(emulatorUrl: null) =>
        AccountId = CloudflareAccounts.Id(Normalize(accountId) ?? throw new OrchestratorDomainException(
            "A Cloudflare account target needs the account's id: 32 hexadecimal characters, as the dashboard shows it "
            + "under Account home."));

    /// <summary>Its provider block's <c>account_id</c>. Every resource a module builds through it is in it.</summary>
    public string AccountId { get; }

    private protected override object Place => AccountId;

    public override ExecutionTargetType Type => ExecutionTargetType.CloudflareAccount;

    public override string ToString() => AccountId;
}

// ── Clusters ──

/// <summary>
/// A Kubernetes cluster, and which EKS or AKS cluster it is when an environment blueprint built it on one.
/// </summary>
/// <remarks>
/// The server may be left out when the credential names it, because a token belongs to one cluster. A cluster on the
/// organisation's own hardware is one of these too, because no client library reads who owns the hardware.
/// </remarks>
public sealed record KubernetesClusterConnection : ExecutionTargetConnection
{
    public KubernetesClusterConnection(
        string? serverUrl = null,
        string? certificateAuthority = null,
        string? @namespace = null,
        string? emulatorUrl = null,
        EksCluster? eks = null,
        AksCluster? aks = null)
        : this(serverUrl, certificateAuthority, @namespace, emulatorUrl)
    {
        Eks = eks;
        Aks = aks;
    }

    /// <summary>
    /// For the store. EF passes no nested value to a constructor, so <see cref="Eks"/> and <see cref="Aks"/> are set
    /// later.
    /// </summary>
    private KubernetesClusterConnection(
        string? serverUrl,
        string? certificateAuthority,
        string? @namespace,
        string? emulatorUrl)
        : base(emulatorUrl)
    {
        ServerUrl = ValidateUrl(serverUrl, nameof(ServerUrl));
        CertificateAuthority = Normalize(certificateAuthority);
        Namespace = Normalize(@namespace);
    }

    public string? ServerUrl { get; }

    /// <summary>The PEM the API server's certificate is verified against, base64-encoded.</summary>
    /// <remarks>
    /// Not a secret, so it is stored here in plaintext and not in the credential. Otherwise correcting a CA would mean
    /// rotating a token.
    /// </remarks>
    public string? CertificateAuthority { get; }

    /// <summary>
    /// The namespace work lands in, when a target is one namespace of a cluster and not the whole cluster. A slot-level
    /// generated target is one.
    /// </summary>
    public string? Namespace { get; }

    /// <summary>The EKS cluster an exchanged token is minted for. Null for a cluster with its own credential.</summary>
    public EksCluster? Eks { get; }

    /// <summary>The AKS cluster an exchange is made for. Null for a cluster with its own credential.</summary>
    public AksCluster? Aks { get; }

    public override ExecutionTargetType Type => ExecutionTargetType.KubernetesCluster;

    private protected override object Place => (ServerUrl, Namespace);

    public override IReadOnlyDictionary<string, string> Fields
    {
        get
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);

            if (ServerUrl is { } server)
                fields[ConnectionFields.ServerUrl] = server;
            if (CertificateAuthority is { } authority)
                fields[ConnectionFields.CertificateAuthority] = authority;
            if (Namespace is { } ns)
                fields[ConnectionFields.Namespace] = ns;
            if (Eks is { } eks)
            {
                fields[ConnectionFields.ClusterName] = eks.ClusterName;
                fields[ConnectionFields.Region] = eks.Region;
            }
            if (Aks is { } aks)
            {
                fields[ConnectionFields.ClusterName] = aks.ClusterName;
                fields[ConnectionFields.ResourceGroup] = aks.ResourceGroup;
            }

            return fields;
        }
    }

    public override string ToString() =>
        ServerUrl is { } server && Namespace is { } ns
            ? $"{server} ({ns})"
            : EmulatorUrl ?? ServerUrl ?? "default";
}

/// <summary>
/// An EKS cluster, by what an IAM token is bound to: its name, and the region the token is signed against.
/// </summary>
/// <remarks>The region is the cluster's, not its account's, because an account has none (ADR011).</remarks>
public sealed record EksCluster
{
    public EksCluster(string clusterName, string region)
    {
        ClusterName = string.IsNullOrWhiteSpace(clusterName)
            ? throw new OrchestratorDomainException("An EKS cluster needs its name.")
            : clusterName.Trim();
        Region = string.IsNullOrWhiteSpace(region)
            ? throw new OrchestratorDomainException("An EKS cluster needs its region.")
            : region.Trim();
    }

    public string ClusterName { get; }

    public string Region { get; }

    /// <summary>Null when either field is missing. Whoever needed the missing field reports it.</summary>
    internal static EksCluster? From(string? clusterName, string? region) =>
        string.IsNullOrWhiteSpace(clusterName) || string.IsNullOrWhiteSpace(region) ? null : new EksCluster(clusterName, region);
}

/// <summary>
/// An AKS cluster, by what Resource Manager knows it by: its name and the resource group it is in. The subscription is
/// its parent target's.
/// </summary>
public sealed record AksCluster
{
    public AksCluster(string clusterName, string resourceGroup)
    {
        ClusterName = string.IsNullOrWhiteSpace(clusterName)
            ? throw new OrchestratorDomainException("An AKS cluster needs its name.")
            : clusterName.Trim();
        ResourceGroup = string.IsNullOrWhiteSpace(resourceGroup)
            ? throw new OrchestratorDomainException("An AKS cluster needs its resource group.")
            : resourceGroup.Trim();
    }

    public string ClusterName { get; }

    public string ResourceGroup { get; }

    /// <summary>Null when either field is missing. Whoever needed the missing field reports it.</summary>
    internal static AksCluster? From(string? clusterName, string? resourceGroup) =>
        string.IsNullOrWhiteSpace(clusterName) || string.IsNullOrWhiteSpace(resourceGroup)
            ? null
            : new AksCluster(clusterName, resourceGroup);
}
