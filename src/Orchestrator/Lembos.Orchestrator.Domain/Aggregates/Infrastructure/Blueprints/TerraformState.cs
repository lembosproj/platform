using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>Where a Terraform level keeps its state.</summary>
public enum TerraformStateType
{
    /// <summary>With the platform, over Terraform's <c>http</c> backend.</summary>
    Platform,

    S3,

    Kubernetes,

    AzureRm,

    Gcs
}

/// <summary>
/// Where a Terraform level keeps its state: with the platform, or in a backend of the target an environment answers its
/// key with. One record per backend, holding only that backend's settings (ADR011).
/// </summary>
/// <remarks>
/// The platform keeps it unless the author says otherwise. A key rather than a target, so one blueprint keeps its
/// state in each environment's own account (see ADR011).
/// </remarks>
public abstract record TerraformState : PolymorphicValueObject<TerraformStateType>
{
    /// <summary>The default: the platform keeps it.</summary>
    public static readonly PlatformState Platform = new();

    /// <summary>The key of the target that keeps it. Null when the platform keeps it.</summary>
    public abstract TargetKey? Key { get; }

    /// <summary>
    /// Whether keeping state as this moves state kept as <paramref name="kept"/>: another backend, or another place in
    /// one. The work compares the target under the key. How a bucket is locked moves nothing.
    /// </summary>
    public bool Moves(TerraformState kept) => Type != kept.Type || !string.Equals(Place, kept.Place, StringComparison.Ordinal);

    /// <summary>As a level's summary shows it: <c>state in S3 under aws</c>.</summary>
    public abstract override string ToString();

    /// <summary>Where in its backend the state sits, beyond the key and the address.</summary>
    private protected virtual string? Place => null;
}

/// <summary>State the platform keeps: versioned, locked, and read back only by the tool step it is handed to.</summary>
public sealed record PlatformState : TerraformState
{
    public override TerraformStateType Type => TerraformStateType.Platform;

    public override TargetKey? Key => null;

    public override string ToString() => "state kept by the platform";
}

/// <summary>
/// State in the bucket of the AWS account an environment answers <see cref="Key"/> with: the bucket its target names,
/// or one the platform makes there.
/// </summary>
public sealed record S3State : TerraformState
{
    /// <param name="prefix">Where in the bucket this level's state sits, ahead of the address the work records.</param>
    public S3State(TargetKey key, S3StateLock? @lock = null, string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.Type != ExecutionTargetType.AwsAccount)
            throw new OrchestratorDomainException($"S3 keeps state in an AWS account, and '{key}' is {Article.Before(key.Provider)} target.");

        Key = key;
        Lock = @lock ?? DynamoTableLock.Default;
        Prefix = string.IsNullOrWhiteSpace(prefix) ? null : prefix.Trim().Trim('/');
    }

    public override TerraformStateType Type => TerraformStateType.S3;

    public override TargetKey Key { get; }

    public S3StateLock Lock { get; }

    public string? Prefix { get; }

    private protected override string? Place => Prefix;

    public override string ToString() =>
        $"state in S3 under {Key}, {Lock}" + (Prefix is null ? string.Empty : $", under {Prefix}/");
}

/// <summary>
/// State in a Secret of the cluster an environment answers <see cref="Key"/> with, locked by a Lease beside it.
/// </summary>
/// <remarks>Never in the cluster the level's own blueprint builds, which publishing refuses (see ADR011).</remarks>
public sealed record KubernetesState : TerraformState
{
    /// <param name="namespace">Where the Secret is kept. Null for the target's namespace.</param>
    public KubernetesState(TargetKey key, string? @namespace = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.Type is not ExecutionTargetType.KubernetesCluster)
            throw new OrchestratorDomainException($"Kubernetes keeps state in a cluster, and '{key}' is {Article.Before(key.Provider)} target.");

        Key = key;
        Namespace = string.IsNullOrWhiteSpace(@namespace) ? null : @namespace.Trim();
    }

    public override TerraformStateType Type => TerraformStateType.Kubernetes;

    public override TargetKey Key { get; }

    public string? Namespace { get; }

    private protected override string? Place => Namespace;

    public override string ToString() =>
        $"state in Kubernetes under {Key}" + (Namespace is null ? string.Empty : $", in namespace {Namespace}");
}

/// <summary>
/// State in a blob of the Azure subscription an environment answers <see cref="Key"/> with, locked by a lease on the
/// blob. The blob is in the storage its target names, or in storage the platform makes there.
/// </summary>
/// <remarks>Read with an Entra token, never with the storage account's keys (see ADR011).</remarks>
public sealed record AzureRmState : TerraformState
{
    /// <param name="prefix">
    /// Where in the container this level's state sits, ahead of the address the work records.
    /// </param>
    public AzureRmState(TargetKey key, string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.Type != ExecutionTargetType.AzureSubscription)
            throw new OrchestratorDomainException($"Azure keeps state in a subscription, and '{key}' is {Article.Before(key.Provider)} target.");

        Key = key;
        Prefix = string.IsNullOrWhiteSpace(prefix) ? null : prefix.Trim().Trim('/');
    }

    public override TerraformStateType Type => TerraformStateType.AzureRm;

    public override TargetKey Key { get; }

    public string? Prefix { get; }

    private protected override string? Place => Prefix;

    public override string ToString() =>
        $"state in Azure under {Key}" + (Prefix is null ? string.Empty : $", under {Prefix}/");
}

/// <summary>
/// State in an object of the GCP project an environment answers <see cref="Key"/> with, in the bucket its target names
/// or one the platform makes there. It is locked by a lock object that Cloud Storage writes only if it is not there.
/// </summary>
/// <remarks>Read with an access token, never with a key.</remarks>
public sealed record GcsState : TerraformState
{
    /// <param name="prefix">Where in the bucket this level's state sits, ahead of the address the work records.</param>
    public GcsState(TargetKey key, string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        if (key.Type != ExecutionTargetType.GcpProject)
            throw new OrchestratorDomainException($"Cloud Storage keeps state in a GCP project, and '{key}' is {Article.Before(key.Provider)} target.");

        Key = key;
        Prefix = string.IsNullOrWhiteSpace(prefix) ? null : prefix.Trim().Trim('/');
    }

    public override TerraformStateType Type => TerraformStateType.Gcs;

    public override TargetKey Key { get; }

    public string? Prefix { get; }

    private protected override string? Place => Prefix;

    public override string ToString() =>
        $"state in Cloud Storage under {Key}" + (Prefix is null ? string.Empty : $", under {Prefix}/");
}

public enum S3StateLockType
{
    DynamoTable,
    Lockfile
}

/// <summary>
/// How S3 state is locked, so two tool steps never write it at once: a table, or the bucket's own conditional writes.
/// </summary>
/// <remarks>There is no unlocked case, because two unlocked tool steps corrupt each other's state silently.</remarks>
public abstract record S3StateLock : PolymorphicValueObject<S3StateLockType>
{
    public abstract override string ToString();
}

/// <summary>Locked in a DynamoDB table of the same account, made on first use.</summary>
public sealed record DynamoTableLock : S3StateLock
{
    /// <summary>The table every level locks in unless its author names another.</summary>
    public static readonly DynamoTableLock Default = new("lembos-tfstate-locks");

    public DynamoTableLock(string table)
    {
        Table = string.IsNullOrWhiteSpace(table)
            ? throw new OrchestratorDomainException("A lock table needs a name.")
            : table.Trim();
    }

    public override S3StateLockType Type => S3StateLockType.DynamoTable;

    public string Table { get; }

    public override string ToString() => $"locked in {Table}";
}

/// <summary>
/// Locked by S3's own conditional writes. There is one less thing to make, but an emulator may not implement
/// conditional writes correctly. So a table is the default, and this one must be chosen.
/// </summary>
public sealed record LockfileLock : S3StateLock
{
    public override S3StateLockType Type => S3StateLockType.Lockfile;

    public override string ToString() => "locked by a lockfile";
}
