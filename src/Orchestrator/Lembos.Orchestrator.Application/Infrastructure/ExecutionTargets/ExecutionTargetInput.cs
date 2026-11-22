using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;

// ── Inputs ──
//
// Where a target is, and what it authenticates with, on the way in: each an object with exactly one member set — a
// connection named for its target's type, `{ awsAccount: { accountId } }`, a credential `{ existing }` or `{ new }`.
// The schema says so with @oneOf, configured in the GraphQL project because this layer references no transport; the
// mappings below refuse any other count as well.
//
// Every type a person registers has a member; a generated target is the platform's to make, never given.

/// <summary>Where a target is: exactly one member set, named for its type.</summary>
public sealed record ExecutionTargetConnectionInput(
    AwsAccountConnectionInput? AwsAccount = null,
    KubernetesClusterConnectionInput? KubernetesCluster = null,
    CloudflareAccountConnectionInput? CloudflareAccount = null,
    AzureSubscriptionConnectionInput? AzureSubscription = null,
    GcpProjectConnectionInput? GcpProject = null);

/// <param name="AccountId">What a run asserts it reached, so a run cannot silently land in the wrong account.</param>
/// <param name="Partition">Which of AWS's clouds the account is in — <c>aws</c> when none is given.</param>
/// <param name="EmulatorUrl">An emulator that replaces AWS. None for AWS itself.</param>
/// <param name="UsePathStyle">For an emulator: whether S3 is addressed by path rather than by bucket host.</param>
/// <param name="StateBucket">
/// The bucket where a level that keeps its state here keeps it. The platform makes one on first use when none is given.
/// </param>
public sealed record AwsAccountConnectionInput(
    string AccountId,
    string? Partition = null,
    string? EmulatorUrl = null,
    bool UsePathStyle = false,
    StateBucketInput? StateBucket = null);

/// <param name="ServerUrl">The cluster's API server. None when its kubeconfig carries it.</param>
/// <param name="CertificateAuthority">The server's CA, as base64 PEM. None when its kubeconfig carries it.</param>
public sealed record KubernetesClusterConnectionInput(string? ServerUrl = null, string? CertificateAuthority = null);

/// <param name="AccountId">
/// The account every resource that a module builds through it lands in: 32 hexadecimal characters.
/// </param>
public sealed record CloudflareAccountConnectionInput(string AccountId);

/// <param name="SubscriptionId">The subscription every resource a module builds through it lands in: a GUID.</param>
/// <param name="Cloud">Which of Azure's clouds it is in — <c>public</c> when none is given.</param>
/// <param name="EmulatorUrl">An emulator that replaces Azure. None for Azure itself.</param>
/// <param name="StateStorage">
/// The storage where a level that keeps its state here keeps it. The platform makes it on first use when none is given.
/// </param>
public sealed record AzureSubscriptionConnectionInput(
    string SubscriptionId,
    string? Cloud = null,
    string? EmulatorUrl = null,
    AzureStateStorageInput? StateStorage = null);

/// <param name="ProjectId">
/// The project every resource that a module builds through it lands in: its id, not its name.
/// </param>
/// <param name="UniverseDomain">Which of Google's universes it is in — Google's own when none is given.</param>
/// <param name="EmulatorUrl">An emulator that replaces Google. None for Google itself.</param>
/// <param name="StateBucket">
/// The bucket where a level that keeps its state here keeps it. The platform makes one on first use when none is given.
/// </param>
public sealed record GcpProjectConnectionInput(
    string ProjectId,
    string? UniverseDomain = null,
    string? EmulatorUrl = null,
    GcsStateBucketInput? StateBucket = null);

/// <summary>
/// Where a level that keeps its state in this subscription keeps it: a location, and any names that the platform
/// should not give itself.
/// </summary>
public sealed record AzureStateStorageInput(
    string Location,
    string? ResourceGroup = null,
    string? StorageAccount = null,
    string? Container = null);

/// <summary>
/// The S3 bucket where a level that keeps its state in this account keeps it. It is a bucket an operator already has.
/// </summary>
public sealed record StateBucketInput(string BucketName, string Region);

/// <summary>
/// Where a level that keeps its state in this project keeps it: a location, and a bucket name when the platform should
/// not give one itself.
/// </summary>
public sealed record GcsStateBucketInput(string Location, string? BucketName = null);

/// <summary>What a target authenticates with: exactly one member set.</summary>
/// <param name="Existing">
/// A credential that its owner's group or a group above it owns, of a type that the target's type takes.
/// </param>
/// <param name="New">A credential to register with it, owned by its owner.</param>
public sealed record TargetCredentialInput(Guid? Existing = null, NewCredentialInput? New = null);

/// <summary>
/// A credential registered with the target that names it, in the same command — so a sheet that connects a new
/// account does not leave a credential behind when the target is refused (ADR017).
/// </summary>
/// <remarks>
/// The target's owner owns it, because that is the narrowest group the target is sure to reach. Move it up later if
/// others need it. It is issued in the target's partition unless the credential names another one.
/// </remarks>
public sealed record NewCredentialInput(string Name, CredentialInput Credential, string? Description = null);

/// <summary>Maps a target's connection and credential from the wire, through the domain's own factories.</summary>
internal static class ExecutionTargetInputMapping
{
    /// <summary>
    /// The connection, which names its type, and where its levels keep their state, for a type that keeps state.
    /// </summary>
    internal static (ExecutionTargetConnection Connection, StateStore? StateStore) ToConnection(
        ExecutionTargetConnectionInput? input) =>
        One(input) switch
        {
            { AwsAccount: { } account } => (
                ExecutionTargetConnection.For(
                    ExecutionTargetType.AwsAccount, account.AccountId, account.EmulatorUrl,
                    usePathStyle: account.UsePathStyle, cloud: account.Partition),
                account.StateBucket is { } bucket ? new StateBucket(bucket.BucketName, bucket.Region) : null),
            { KubernetesCluster: { } cluster } => (
                ExecutionTargetConnection.For(
                    ExecutionTargetType.KubernetesCluster, serverUrl: cluster.ServerUrl,
                    certificateAuthority: cluster.CertificateAuthority),
                null),
            { CloudflareAccount: { } cloudflare } => (
                ExecutionTargetConnection.For(ExecutionTargetType.CloudflareAccount, cloudflare.AccountId),
                null),
            { AzureSubscription: { } azure } => (
                ExecutionTargetConnection.For(
                    ExecutionTargetType.AzureSubscription, azure.SubscriptionId, azure.EmulatorUrl, cloud: azure.Cloud),
                azure.StateStorage is { } storage
                    ? new AzureStateStorage(storage.Location, storage.ResourceGroup, storage.StorageAccount, storage.Container)
                    : null),
            { GcpProject: { } gcp } => (
                ExecutionTargetConnection.For(
                    ExecutionTargetType.GcpProject, gcp.ProjectId, gcp.EmulatorUrl, cloud: gcp.UniverseDomain),
                gcp.StateBucket is { } gcs ? new GcsStateBucket(gcs.Location, gcs.BucketName) : null),
            _ => throw new InvalidOperationException("One member is set; it was counted.")
        };

    /// <summary>
    /// The credential a target names, or the one to register with it. Refused unless exactly one of the two is given.
    /// </summary>
    internal static TargetCredentialInput One(TargetCredentialInput? input) =>
        input is { Existing: not null, New: null } or { Existing: null, New: not null }
            ? input
            : throw new OrchestratorDomainException(
                "Name the credential the target authenticates with, or give a new one — one of the two.");

    private static ExecutionTargetConnectionInput One(ExecutionTargetConnectionInput? input)
    {
        var given = input is null
            ? 0
            : new object?[]
                {
                    input.AwsAccount, input.KubernetesCluster, input.CloudflareAccount,
                    input.AzureSubscription, input.GcpProject
                }
                .Count(member => member is not null);

        return given == 1
            ? input!
            : throw new OrchestratorDomainException(
                "A target's connection is given as one type — awsAccount, kubernetesCluster, cloudflareAccount, "
                + "azureSubscription or gcpProject — and "
                + $"{(given == 0 ? "none was given" : $"{given} were given")}.");
    }
}
