using System.Text.RegularExpressions;
using Lembos.Core.Configuration;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Seeding;

/// <summary>Whether this instance should populate itself with the sample organization.</summary>
/// <remarks>
/// Off by default, so a deployment that says nothing gets an empty catalog, not invented teams and systems that nobody
/// can trust. A setting, not an environment check, because the integration tests want it on however the app host was
/// started.
/// </remarks>
public sealed class SampleDataConfig : IValidatableConfig
{
    public const string SectionName = "SampleData";

    /// <summary>When true, the Orchestrator seeds <see cref="Northwind"/> after its own essential seeding.</summary>
    /// <remarks>
    /// Applied once: the seeder does nothing when it finds its data. Turning this off does not remove what was written.
    /// </remarks>
    public bool Enabled { get; set; }

    /// <summary>
    /// The cloud the sample is built in: <c>aws</c> or <c>azure</c>. One at a time, so a local run builds two
    /// environments and not one pair per cloud; each cloud is given the same environments, slots and workloads.
    /// </summary>
    public string Cloud { get; set; } = Aws;

    public const string Aws = "aws";
    public const string Azure = "azure";

    /// <summary>
    /// The domain the sample's people and group addresses are at. Their mailboxes are fixed, so a domain that receives
    /// mail needs one alias for each: the five people's and the three groups' that are connected.
    /// </summary>
    /// <remarks>
    /// A setting, because an installation tried by real people sends the invitations, and only a domain somebody reads
    /// lets those people accept them and sign in.
    /// </remarks>
    public string EmailDomain { get; set; } = Northwind.MailDomain;

    /// <summary>
    /// The domain the sample's environments publish their services under: northwind/sandbox's are at
    /// <c>{component}-{slot}.sandbox.northwind.{IngressDomain}</c>.
    /// </summary>
    /// <remarks>
    /// A setting, because only a domain that reaches the environments' load balancers lets somebody call a service the
    /// sample deployed. The lab's is <c>dev.localhost</c>, which a browser sends to this machine.
    /// </remarks>
    public string IngressDomain { get; set; } = Northwind.IngressDomain;

    /// <summary>
    /// The port the environments' load balancers are reached on from outside, where it is not HTTP's own 80. The lab's
    /// is 4480, where the app host publishes the emulator's port 80. A component's address carries it.
    /// </summary>
    public int? IngressPort { get; set; }

    public IEnumerable<string> Validate()
    {
        string[] clouds = [Aws, Azure];

        if (!clouds.Contains(Cloud, StringComparer.Ordinal))
            yield return $"SampleData:Cloud is '{Cloud}'. The sample is built in one of: {string.Join(", ", clouds)}.";

        if (Uri.CheckHostName(EmailDomain) != UriHostNameType.Dns || !EmailDomain.Contains('.'))
            yield return $"SampleData:EmailDomain is '{EmailDomain}', which is not a domain such as {Northwind.MailDomain}.";

        if (Uri.CheckHostName(IngressDomain) != UriHostNameType.Dns || !IngressDomain.Contains('.'))
            yield return $"SampleData:IngressDomain is '{IngressDomain}', which is not a domain such as {Northwind.IngressDomain}.";

        if (IngressPort is < 1 or > 65535)
            yield return $"SampleData:IngressPort is {IngressPort}. It is a port, from 1 to 65535.";

        if (Cloud == Azure && AzureSubscriptionId is { Length: > 0 } && (AzureLocation is null || AzureKubernetesVersion is null))
            yield return "SampleData:AzureSubscriptionId names a real subscription, so SampleData:AzureLocation and "
                + "SampleData:AzureKubernetesVersion must name a region it has room in and a version AKS offers there. "
                + $"The defaults, {Northwind.AzureRegion} and {Northwind.AzureKubernetesVersion}, suit only the emulator.";

        if (AzureLocation is { Length: > 0 } location && !location.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character)))
            yield return $"SampleData:AzureLocation is '{location}'. It is a region's name, such as swedencentral.";

        if (AzureKubernetesVersion is { Length: > 0 } version && !Regex.IsMatch(version, @"^\d+\.\d+(\.\d+)?$"))
            yield return $"SampleData:AzureKubernetesVersion is '{version}'. It is a version such as 1.34 or 1.34.2.";

        foreach (var (key, value) in new[]
                 {
                     (nameof(AzureSubscriptionId), AzureSubscriptionId),
                     (nameof(AzureClientId), AzureClientId),
                     (nameof(AzureTenantId), AzureTenantId)
                 })
        {
            if (value is { Length: > 0 } && !Guid.TryParse(value, out _))
                yield return $"SampleData:{key} is '{value}', which is not a GUID. The sample's Azure subscription would not be seeded.";
        }

        if (AwsAccountId is { Length: > 0 } account && !Regex.IsMatch(account, @"^\d{12}$"))
            yield return $"SampleData:AwsAccountId is '{account}'. It is an account's twelve digits, such as 123456789012.";

        if (AwsRoleArn is { Length: > 0 } role && !Regex.IsMatch(role, @"^arn:[a-z-]+:iam::\d{12}:role/.+$"))
            yield return $"SampleData:AwsRoleArn is '{role}'. It is a role's ARN, such as arn:aws:iam::123456789012:role/lembos-sample.";
    }

    /// <summary>
    /// Where the local AWS emulator listens, written onto the connection of every seeded account. Not used where
    /// <see cref="AwsAccountId"/> names a real account.
    /// </summary>
    /// <remarks>Configured, because the worker reaches the emulator by container DNS, and only the app host knows that name.</remarks>
    public string? EmulatorEndpointUrl { get; set; } = "https://floci-aws-lembos.dev.localhost:4566";

    /// <summary>
    /// A real AWS account to build the sample in, instead of the emulator's. Both of the sample's accounts name it, and
    /// neither names the emulator, so it is reached at AWS's own endpoints. Everything built there is billed.
    /// </summary>
    public string? AwsAccountId { get; set; }

    /// <summary>
    /// The role a real account is reached as, which the Orchestrator assumes for each session. Null for each pod's own
    /// identity.
    /// </summary>
    /// <remarks>
    /// A role is one identity for both services: the Worker builds a cluster as it, so the cluster grants it access, and
    /// the Orchestrator signs the cluster's token as it. Each pod's own identity is two, the Worker's and the
    /// Orchestrator's, so the Orchestrator's also needs access to the clusters the Worker builds.
    /// </remarks>
    public string? AwsRoleArn { get; set; }

    /// <summary>
    /// The role the seeded AWS accounts are reached as, which the app host makes in the emulator once it is ready.
    /// </summary>
    /// <remarks>
    /// When null, they are reached with the emulator's deployer key instead. That is enough for every AWS call, but
    /// Floci 2.x refuses a cluster token signed with it, so a slot's namespace and a chart's release could not be made.
    /// </remarks>
    public string? EmulatorRoleArn { get; set; }

    /// <summary>
    /// Where the local Azure emulator listens: Entra's sign-in and Resource Manager, for the seeded subscription.
    /// </summary>
    /// <remarks>
    /// Not used where <see cref="AzureSubscriptionId"/> names a real subscription.
    /// </remarks>
    public string? AzureEmulatorEndpointUrl { get; set; } = "https://floci-az-lembos.dev.localhost:4577";

    /// <summary>
    /// A real subscription to build the sample's Azure environments in, instead of the emulator's. Its id, as the
    /// subscription's Overview page shows it.
    /// </summary>
    /// <remarks>
    /// Reached as the managed identity the platform runs with (<see cref="AzureClientId"/>), so the sample keeps no
    /// secret. Everything the environment builds there is billed.
    /// </remarks>
    public string? AzureSubscriptionId { get; set; }

    /// <summary>
    /// The region the Azure environments are built in. Null for <see cref="Northwind.AzureRegion"/>, which only the
    /// emulator accepts from every subscription.
    /// </summary>
    public string? AzureLocation { get; set; }

    /// <summary>
    /// The Kubernetes version of the Azure environments' clusters. Null for
    /// <see cref="Northwind.AzureKubernetesVersion"/>, which only the emulator still accepts.
    /// </summary>
    public string? AzureKubernetesVersion { get; set; }

    /// <summary>
    /// The VM size of the Azure environments' nodes, where the stage's is not offered. Null keeps the stage's.
    /// </summary>
    public string? AzureNodeVmSize { get; set; }

    /// <summary>
    /// The client id of the managed identity a real subscription is reached as. Null for the platform's own.
    /// </summary>
    /// <remarks>
    /// On AKS, the Worker's: it runs Terraform as that identity, so a cluster it builds grants that identity access, and
    /// the Orchestrator signs in as the same one to exchange it for the cluster's token.
    /// </remarks>
    public string? AzureClientId { get; set; }

    /// <summary>The tenant of that identity. Null to take it from the environment.</summary>
    public string? AzureTenantId { get; set; }

    /// <summary>
    /// A session on the local webhook catcher, which the root group's webhook points at. When null, no webhook is
    /// seeded.
    /// </summary>
    /// <remarks>
    /// The catcher does for events what MailPit does for mail. Only the app host sets it, because a webhook pointed at
    /// an address that nothing serves would only fail its test event.
    /// </remarks>
    public string? WebhookTesterUrl { get; set; }
}
