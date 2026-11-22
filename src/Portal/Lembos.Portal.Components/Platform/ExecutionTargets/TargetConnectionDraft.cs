using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Credentials;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Platform.ExecutionTargets;

/// <summary>
/// Where a target is, while it is written in a sheet. It is sent as its type's member of the connection input. There is
/// one class for each type the Portal registers, and that type's fields component edits it.
/// </summary>
public abstract class TargetConnectionDraft
{
    /// <summary>
    /// Its type. It is also the member it is sent as, and the name the server uses as the key of its errors.
    /// </summary>
    public abstract string Type { get; }

    public abstract ExecutionTargetConnectionInput ToInput();

    /// <summary>
    /// Where a credential registered with the target is issued: the target's own emulator, or its server and CA. So the
    /// sheet asks for it once.
    /// </summary>
    public abstract CredentialIssuer Issuer { get; }

    /// <summary>Starts from where a registered target is now, for an edit.</summary>
    public virtual void Load(IGetExecutionTargetConnection_ExecutionTarget current) { }

    protected static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class AwsAccountConnectionDraft : TargetConnectionDraft
{
    public override string Type => nameof(ExecutionTargetType.AwsAccount);

    public string? AccountId { get; set; }
    public string? Partition { get; set; } = "aws";
    public string? EmulatorUrl { get; set; }

    /// <summary>For an emulator only: whether S3 is addressed by path. Dropped when no emulator is given.</summary>
    public bool UsePathStyle { get; set; }

    /// <summary>The bucket that its levels keep their state in. Null to have one made on first use.</summary>
    public string? StateBucketName { get; set; }

    public string? StateBucketRegion { get; set; }

    public override ExecutionTargetConnectionInput ToInput() => new()
    {
        AwsAccount = new AwsAccountConnectionInput
        {
            AccountId = Trimmed(AccountId) ?? string.Empty,
            Partition = Trimmed(Partition),
            EmulatorUrl = Trimmed(EmulatorUrl),
            UsePathStyle = UsePathStyle && Trimmed(EmulatorUrl) is not null,
            // Sent as it is: an edit that left it out would take the bucket away.
            StateBucket = Trimmed(StateBucketName) is { } bucket
                ? new StateBucketInput { BucketName = bucket, Region = Trimmed(StateBucketRegion) ?? string.Empty }
                : null
        }
    };

    public override CredentialIssuer Issuer => new(EmulatorUrl: Trimmed(EmulatorUrl));

    public override void Load(IGetExecutionTargetConnection_ExecutionTarget current)
    {
        if (current is not IAwsAccountConnectionEditFields account)
            return;

        (AccountId, Partition, EmulatorUrl, UsePathStyle) =
            (account.AccountId, CloudLabels.Token(account.Partition), current.EmulatorUrl, account.UsePathStyle);
        (StateBucketName, StateBucketRegion) = (account.StateBucket?.BucketName, account.StateBucket?.Region);
    }
}

/// <summary>
/// A cluster's connection: a Kubernetes API server and its CA, or neither when a kubeconfig carries them.
/// </summary>
public sealed class KubernetesClusterConnectionDraft : TargetConnectionDraft
{
    public override string Type => nameof(ExecutionTargetType.KubernetesCluster);

    public string? ServerUrl { get; set; }
    public string? CertificateAuthority { get; set; }

    public override CredentialIssuer Issuer =>
        new(ServerUrl: Trimmed(ServerUrl), CertificateAuthority: Trimmed(CertificateAuthority));

    public override void Load(IGetExecutionTargetConnection_ExecutionTarget current)
    {
        if (current is IKubernetesClusterConnectionEditFields cluster)
            (ServerUrl, CertificateAuthority) = (cluster.ServerUrl, cluster.CertificateAuthority);
    }

    public override ExecutionTargetConnectionInput ToInput() => new()
    {
        KubernetesCluster = new KubernetesClusterConnectionInput
        {
            ServerUrl = Trimmed(ServerUrl),
            CertificateAuthority = Trimmed(CertificateAuthority)
        }
    };
}

public sealed class CloudflareAccountConnectionDraft : TargetConnectionDraft
{
    public override string Type => nameof(ExecutionTargetType.CloudflareAccount);

    public string? AccountId { get; set; }

    public override ExecutionTargetConnectionInput ToInput() => new()
    {
        CloudflareAccount = new CloudflareAccountConnectionInput { AccountId = Trimmed(AccountId) ?? string.Empty }
    };

    /// <remarks>There is no emulator for Cloudflare, so a token registered with it is Cloudflare's own.</remarks>
    public override CredentialIssuer Issuer => new();

    public override void Load(IGetExecutionTargetConnection_ExecutionTarget current)
    {
        if (current is ICloudflareAccountConnectionEditFields account)
            AccountId = account.CloudflareAccountId;
    }
}

public sealed class AzureSubscriptionConnectionDraft : TargetConnectionDraft
{
    public override string Type => nameof(ExecutionTargetType.AzureSubscription);

    public string? SubscriptionId { get; set; }
    public string? Cloud { get; set; } = "public";
    public string? EmulatorUrl { get; set; }

    /// <summary>
    /// Where its levels keep their state: a location, and any names that the platform should not choose itself. Without
    /// a location, keeping state in Azure is refused.
    /// </summary>
    public string? StateLocation { get; set; }
    public string? StateResourceGroup { get; set; }
    public string? StateStorageAccount { get; set; }
    public string? StateContainer { get; set; }

    public override ExecutionTargetConnectionInput ToInput() => new()
    {
        AzureSubscription = new AzureSubscriptionConnectionInput
        {
            SubscriptionId = Trimmed(SubscriptionId) ?? string.Empty,
            Cloud = Trimmed(Cloud),
            EmulatorUrl = Trimmed(EmulatorUrl),
            // Sent as it is: an edit that left it out would take the storage away.
            StateStorage = Trimmed(StateLocation) is { } location
                ? new AzureStateStorageInput
                {
                    Location = location,
                    ResourceGroup = Trimmed(StateResourceGroup),
                    StorageAccount = Trimmed(StateStorageAccount),
                    Container = Trimmed(StateContainer)
                }
                : null
        }
    };

    public override CredentialIssuer Issuer => new(EmulatorUrl: Trimmed(EmulatorUrl));

    public override void Load(IGetExecutionTargetConnection_ExecutionTarget current)
    {
        if (current is not IAzureSubscriptionConnectionEditFields subscription)
            return;

        (SubscriptionId, Cloud, EmulatorUrl) = (subscription.SubscriptionId, CloudLabels.Token(subscription.Cloud), current.EmulatorUrl);
        (StateLocation, StateResourceGroup, StateStorageAccount, StateContainer) = (
            subscription.StateStorage?.Location, subscription.StateStorage?.ResourceGroup,
            subscription.StateStorage?.StorageAccount, subscription.StateStorage?.Container);
    }
}

public sealed class GcpProjectConnectionDraft : TargetConnectionDraft
{
    public override string Type => nameof(ExecutionTargetType.GcpProject);

    public string? ProjectId { get; set; }

    /// <summary>A sovereign cloud's universe; Google's own when empty.</summary>
    public string? UniverseDomain { get; set; }

    public string? EmulatorUrl { get; set; }

    /// <summary>
    /// Where its levels keep their state: a location, and a bucket name when the platform should not choose one itself.
    /// Without a location, keeping state in Cloud Storage is refused.
    /// </summary>
    public string? StateLocation { get; set; }
    public string? StateBucketName { get; set; }

    public override ExecutionTargetConnectionInput ToInput() => new()
    {
        GcpProject = new GcpProjectConnectionInput
        {
            ProjectId = Trimmed(ProjectId) ?? string.Empty,
            UniverseDomain = Trimmed(UniverseDomain),
            EmulatorUrl = Trimmed(EmulatorUrl),
            // Sent as it is: an edit that left it out would take the bucket away.
            StateBucket = Trimmed(StateLocation) is { } location
                ? new GcsStateBucketInput { Location = location, BucketName = Trimmed(StateBucketName) }
                : null
        }
    };

    public override CredentialIssuer Issuer => new(EmulatorUrl: Trimmed(EmulatorUrl));

    public override void Load(IGetExecutionTargetConnection_ExecutionTarget current)
    {
        if (current is not IGcpProjectConnectionEditFields project)
            return;

        (ProjectId, UniverseDomain, EmulatorUrl) = (project.ProjectId, project.UniverseDomain, current.EmulatorUrl);
        (StateLocation, StateBucketName) = (project.GcsStateBucket?.Location, project.GcsStateBucket?.BucketName);
    }
}
