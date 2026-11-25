using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Aws;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>
/// Turns the credential a target names into material a step can use for a limited time, one record per material
/// (see ADR011).
/// </summary>
internal sealed class ExecutionTargetSessionBroker(
    CredentialSecrets secrets,
    GoogleTokens google,
    AksAccess aks,
    TimeProvider clock) : IExecutionTargetSessionBroker
{
    public async Task<ExecutionTargetSession> IssueAsync(
        ExecutionTarget target,
        ExecutionTarget? parent,
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(credential);

        var named = parent ?? target;

        // Asked again here, where the secret is read: an installation's declaration can give a credential another
        // type, and a target must not be handed material in a shape its method does not take.
        if (credential.TargetMethod != named.Method)
        {
            throw new OrchestratorDomainException(
                $"'{named.Name}' authenticates by {named.Method}, and '{credential.Name}' is a "
                + $"{credential.Type} credential now. Name one that fits.");
        }

        // Exchanged rather than held: the parent's session is opened and a token minted from it.
        if (target.IsGenerated)
        {
            return await IssueExchangeAsync(
                target,
                parent ?? throw new OrchestratorDomainException(
                    $"'{target.Name}' is reached through a parent, and none was given."),
                credential,
                requestedLifetime,
                ct);
        }

        return target.Type switch
        {
            ExecutionTargetType.AwsAccount => await IssueAwsAsync(target, credential, requestedLifetime, ct),
            // Handed over as itself: Cloudflare issues nothing shorter-lived from a token.
            ExecutionTargetType.CloudflareAccount => new CloudflareSession(
                secrets.Of(credential)!.Token!, Expiry(requestedLifetime)),
            ExecutionTargetType.AzureSubscription => IssueAzure(target, credential, requestedLifetime),
            ExecutionTargetType.GcpProject => await IssueGcpAsync(target, credential, requestedLifetime, ct),
            _ => IssueKubernetes(target, credential, requestedLifetime)
        };
    }

    /// <summary>
    /// A session on a GCP project: an access token minted here from a key or by impersonation, so neither the key nor
    /// the Orchestrator's own identity leaves. Or the worker's own Google identity, named.
    /// </summary>
    /// <remarks>
    /// The token is minted at the project's emulator where it has one. Otherwise the platform would sign in to Google
    /// and then build in the emulator.
    /// </remarks>
    private async Task<ExecutionTargetSession> IssueGcpAsync(
        ExecutionTarget target,
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct)
    {
        var project = (GcpProjectConnection)target.Connection;
        var place = new GcpProjectPlace(project.ProjectId, project.UniverseDomain, project.EmulatorUrl);

        switch (credential.Identity)
        {
            case GcpServiceAccountKeyIdentity key:
                {
                    var token = await google.FromKeyAsync(
                        new GcpServiceAccountKeyIdentity(key.ServiceAccount, key.UniverseDomain, project.EmulatorUrl ?? key.EmulatorUrl),
                        secrets.Of(credential)!.Token, ct);

                    return new GcpTokenSession(token.AccessToken, key.ServiceAccount, place, Earliest(token, requestedLifetime));
                }

            case GcpImpersonationIdentity impersonation:
                {
                    var token = await google.ImpersonateAsync(
                        new GcpImpersonationIdentity(
                            impersonation.ServiceAccount, impersonation.UniverseDomain,
                            project.EmulatorUrl ?? impersonation.EmulatorUrl),
                        ct);

                    return new GcpTokenSession(
                        token.AccessToken, impersonation.ServiceAccount, place, Earliest(token, requestedLifetime));
                }

            case GcpAmbientIdentity ambient:
                return new GcpAmbientSession(ambient.UniverseDomain, place, Expiry(requestedLifetime));

            default:
                throw new OrchestratorDomainException(
                    $"'{target.Name}' is a GCP project, and '{credential.Name}' is {Article.Before(credential.Type)} credential.");
        }
    }

    private DateTimeOffset Earliest(GoogleToken token, TimeSpan requestedLifetime) =>
        token.ExpiresAt < Expiry(requestedLifetime) ? token.ExpiresAt : Expiry(requestedLifetime);

    /// <summary>
    /// A session on an Azure subscription: a service principal's secret, or the managed identity the worker carries.
    /// The secret itself is handed over because the Azure provider takes no token in its place.
    /// </summary>
    private ExecutionTargetSession IssueAzure(ExecutionTarget target, Credential credential, TimeSpan requestedLifetime)
    {
        var subscription = (AzureSubscriptionConnection)target.Connection;
        var place = new AzureSubscriptionPlace(subscription.SubscriptionId, subscription.Cloud.Token(), subscription.EmulatorUrl);

        return credential.Identity switch
        {
            AzureServicePrincipalIdentity principal => new AzureServicePrincipalSession(
                principal.TenantId, principal.ClientId, secrets.Of(credential)!.Token!,
                subscription.EmulatorUrl ?? principal.EmulatorUrl ?? subscription.Cloud.SignInUrl(),
                place, Expiry(requestedLifetime)),
            AzureAmbientIdentity ambient => new AzureAmbientSession(
                ambient.ClientId, ambient.TenantId, place, Expiry(requestedLifetime)),
            _ => throw new OrchestratorDomainException(
                $"'{target.Name}' is an Azure subscription, and '{credential.Name}' is {Article.Before(credential.Type)} credential.")
        };
    }

    public async Task<ExecutionTargetSession> IssueForCredentialAsync(
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(credential);

        switch (credential.Identity)
        {
            case AwsAmbientIdentity ambient:
                return new AwsSession(
                    null, ambient.Partition.DefaultRegion(), ambient.EmulatorUrl, false, Expiry(requestedLifetime));

            case AwsAccessKeyIdentity key:
                return new AwsSession(
                    new AwsSessionKeys(key.AccessKeyId, secrets.Of(credential)!.Token!), key.Partition.DefaultRegion(),
                    key.EmulatorUrl, false, Expiry(requestedLifetime));

            case AwsRoleIdentity role:
                {
                    // Assumed here, as a target's session assumes it: a trust policy that no longer lets the platform
                    // in is the answer, and the Worker is never handed a way to try.
                    Amazon.SecurityToken.Model.Credentials assumed;

                    try
                    {
                        assumed = await new AwsAccess(
                            AwsAccessMethod.AssumeRole,
                            SessionName: $"lembos-check-{credential.Name.Name}".Replace('/', '-'),
                            // STS inside the role's partition: GovCloud's is not reached through the global one.
                            Region: role.Partition.DefaultRegion(),
                            EndpointUrl: role.EmulatorUrl,
                            RoleArn: role.RoleArn,
                            ExternalId: role.ExternalId).AssumeAsync(requestedLifetime, ct);
                    }
                    catch (Amazon.Runtime.AmazonServiceException refused)
                    {
                        throw new CredentialRefusedException(
                            VerificationStatus.Unauthorized,
                            $"AWS would not let the platform assume {role.RoleArn}: {refused.Message}");
                    }

                    return new AwsSession(
                        new AwsSessionKeys(assumed.AccessKeyId, assumed.SecretAccessKey, assumed.SessionToken),
                        role.Partition.DefaultRegion(), role.EmulatorUrl, false,
                        assumed.Expiration ?? Expiry(requestedLifetime));
                }

            case CloudflareApiTokenIdentity:
                return new CloudflareSession(secrets.Of(credential)!.Token!, Expiry(requestedLifetime));

            case AzureAmbientIdentity ambient:
                return new AzureAmbientSession(ambient.ClientId, ambient.TenantId, Subscription: null, Expiry(requestedLifetime));

            case GcpAmbientIdentity ambient:
                return new GcpAmbientSession(ambient.UniverseDomain, Project: null, Expiry(requestedLifetime));

            default:
                // Its own check goes where it was issued: the server its identity names — or, for a kubeconfig, the one
                // it names itself. No CA means the server's certificate is signed by a public one, so the public roots
                // verify it. Never skipped: nothing here is an emulator to make an exception for.
                return Cluster(
                    credential, cluster => (cluster.ServerUrl, cluster.CertificateAuthority, false), @namespace: null,
                    Expiry(requestedLifetime));
        }
    }

    /// <summary>
    /// A session on a cluster from a Kubernetes credential: the whole kubeconfig, or its token or client certificate
    /// against the server that <paramref name="reach"/> gives, verified as it says.
    /// </summary>
    /// <param name="reach">The server, its CA and whether to skip verification, from the issuing cluster.</param>
    private ExecutionTargetSession Cluster(
        Credential credential,
        Func<KubeCluster, (string Host, string? CertificateAuthority, bool SkipsVerification)> reach,
        string? @namespace,
        DateTimeOffset expiresAt)
    {
        switch (credential.Identity)
        {
            case KubeConfigIdentity:
                return new KubeconfigSession(secrets.Of(credential)!.Token!, expiresAt);

            case KubeTokenIdentity token:
                {
                    var (host, authority, skips) = reach(token.Cluster);
                    return new KubeTokenSession(host, authority, skips, @namespace, secrets.Of(credential)!.Token!, expiresAt);
                }

            case KubeClientCertificateIdentity certificate:
                {
                    var (host, authority, skips) = reach(certificate.Cluster);
                    return new KubeClientCertificateSession(
                        host, authority, skips, @namespace, certificate.Certificate, secrets.Of(credential)!.PrivateKey!,
                        expiresAt);
                }

            default:
                throw new OrchestratorDomainException(
                    $"'{credential.Name}' is {Article.Before(credential.Type)} credential, which does not reach a cluster.");
        }
    }

    private async Task<AwsSession> IssueAwsAsync(
        ExecutionTarget target,
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct)
    {
        switch (credential.Identity)
        {
            case AwsAmbientIdentity:
                // No keys: the worker's own instance profile or IRSA is the credential, and the SDK will find it. Said
                // as a session without keys, so a caller never takes the absence of keys for a session that failed.
                return Session(target, keys: null, Expiry(requestedLifetime));

            case AwsAccessKeyIdentity key:
                return Session(
                    target, new AwsSessionKeys(key.AccessKeyId, secrets.Of(credential)!.Token!), Expiry(requestedLifetime));

            case AwsRoleIdentity role:
                {
                    var assumed = await Role(target, role).AssumeAsync(requestedLifetime, ct);

                    return Session(
                        target, new AwsSessionKeys(assumed.AccessKeyId, assumed.SecretAccessKey, assumed.SessionToken),
                        assumed.Expiration ?? Expiry(requestedLifetime));
                }

            default:
                throw new OrchestratorDomainException(
                    $"'{credential.Name}' is {Article.Before(credential.Type)} credential, which does not reach an AWS account.");
        }
    }

    /// <summary>The role an <c>AwsRole</c> credential names, reached from whatever this process runs as.</summary>
    /// <remarks>
    /// STS is asked at the target's emulator where it has one. Otherwise the platform would authenticate against real
    /// AWS and then provision into the emulator. A real account is asked in the role's partition, because GovCloud's
    /// STS is not the commercial one (ADR011).
    /// </remarks>
    private static AwsAccess Role(ExecutionTarget target, AwsRoleIdentity role) =>
        new(
            AwsAccessMethod.AssumeRole,
            // Recognisable in CloudTrail, which is where somebody will look when they ask what the platform did in
            // their account.
            SessionName: $"lembos-{target.Name.Name}".Replace('/', '-'),
            Region: target.Connection.IsEmulated
                ? (target as AwsAccountTarget)?.StateBucket?.Region
                : role.Partition.DefaultRegion(),
            EndpointUrl: target.Connection.EmulatorUrl,
            RoleArn: role.RoleArn,
            ExternalId: role.ExternalId);

    /// <summary>
    /// A session on a generated target: its parent's, exchanged for access to what a provision built in the parent.
    /// </summary>
    /// <remarks>
    /// The worker receives a token or a client certificate, as a registered cluster's credential gives, so no executor
    /// knows that the cluster was built rather than registered (ADR011).
    /// </remarks>
    private async Task<ExecutionTargetSession> IssueExchangeAsync(
        ExecutionTarget target,
        ExecutionTarget parent,
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct)
    {
        var connection = target.Connection as KubernetesClusterConnection
            ?? throw new OrchestratorDomainException($"'{target.Name}' is {Article.Before(target.Type)}, which is not reached by exchange.");

        return target.Method switch
        {
            CredentialMethod.EksIamTokenExchange => await IssueEksAsync(target, parent, connection, credential, requestedLifetime, ct),
            CredentialMethod.AksEntraTokenExchange or CredentialMethod.AksAdminCredentialExchange =>
                await IssueAksAsync(target, parent, connection, credential, requestedLifetime, ct),
            _ => throw new OrchestratorDomainException($"'{target.Name}' is reached by {target.Method}, which exchanges nothing.")
        };
    }

    /// <summary>
    /// An AKS cluster's session: the parent subscription's identity signs in, and either Entra gives a token for the
    /// cluster's API or Resource Manager gives the cluster's admin credential.
    /// </summary>
    private async Task<ExecutionTargetSession> IssueAksAsync(
        ExecutionTarget target,
        ExecutionTarget parent,
        KubernetesClusterConnection connection,
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct)
    {
        var cluster = connection.Aks
            ?? throw new OrchestratorDomainException(
                $"'{target.Name}' names no AKS cluster, so there is nothing to sign in to.");
        var subscription = parent.Connection as AzureSubscriptionConnection
            ?? throw new OrchestratorDomainException($"'{parent.Name}' is {Article.Before(parent.Type)}, not an Azure subscription.");

        var session = IssueAzure(parent, credential, requestedLifetime);

        var issued = target.Method == CredentialMethod.AksEntraTokenExchange
            ? await aks.EntraTokenAsync(session, ct)
            : await aks.AdminCredentialAsync(session, subscription, cluster, ct);

        var (authority, skips) = ServerTrust(connection, target.Name.ToString(), issued.CertificateAuthority);
        var expiresAt = issued.ExpiresAt is { } tokenExpiry && tokenExpiry < session.ExpiresAt ? tokenExpiry : session.ExpiresAt;

        return issued.Token is { } token
            ? new KubeTokenSession(connection.ServerUrl!, authority, skips, connection.Namespace, token, expiresAt)
            : new KubeClientCertificateSession(
                connection.ServerUrl!, authority, skips, connection.Namespace, issued.Certificate!, issued.Key!, expiresAt);
    }

    /// <summary>An EKS cluster's session: a token minted with the parent account's keys.</summary>
    private async Task<ExecutionTargetSession> IssueEksAsync(
        ExecutionTarget target,
        ExecutionTarget parent,
        KubernetesClusterConnection connection,
        Credential credential,
        TimeSpan requestedLifetime,
        CancellationToken ct)
    {
        var eks = connection.Eks
            ?? throw new OrchestratorDomainException(
                $"'{target.Name}' names no EKS cluster, so there is nothing to mint a token for.");

        var session = await IssueAwsAsync(parent, credential, requestedLifetime, ct);

        var (accessKeyId, secretAccessKey, sessionToken) = session.Keys is { } keys
            ? (keys.AccessKeyId, keys.SecretAccessKey, keys.SessionToken)
            : await AmbientAsync();

        var now = clock.GetUtcNow();

        var token = EksToken.For(
            eks.ClusterName,
            eks.Region,
            accessKeyId,
            secretAccessKey,
            sessionToken,
            now);

        var (authority, skips) = ServerTrust(connection, target.Name.ToString());

        // An EKS token is accepted for fifteen minutes whatever was asked for; a session claiming longer
        // would be a promise the cluster does not keep. A step needing longer asks again.
        var expiresAt = new[] { session.ExpiresAt, now.AddMinutes(14) }.Min();

        return new KubeTokenSession(connection.ServerUrl!, authority, skips, connection.Namespace, token, expiresAt);

        // The parent authenticates as whatever this process runs as — an instance profile, IRSA — so the
        // token is signed with what the SDK's own chain resolves.
        static async Task<(string, string, string?)> AmbientAsync()
        {
            var credentials = await new AwsAccess(AwsAccessMethod.Ambient, "lembos").Credentials()
                .GetCredentialsAsync();

            return (credentials.AccessKey, credentials.SecretKey, credentials.Token);
        }
    }

    private ExecutionTargetSession IssueKubernetes(
        ExecutionTarget target,
        Credential credential,
        TimeSpan requestedLifetime)
    {
        var connection = (KubernetesClusterConnection)target.Connection;

        // The target's own server and CA where it names them, else the cluster its credential was issued by: a token
        // belongs to one cluster, so a target needs say nothing its credential already does. A whole kubeconfig carries
        // its own server and trust.
        return Cluster(
            credential,
            cluster =>
            {
                var (authority, skips) = ServerTrust(
                    connection, target.Name.ToString(), connection.ServerUrl is null ? cluster.CertificateAuthority : null);
                return (connection.ServerUrl ?? cluster.ServerUrl, authority, skips);
            },
            @namespace: null,
            Expiry(requestedLifetime));
    }

    /// <summary>What a tool step verifies the API server with: its CA, or — for an emulator alone — nothing.</summary>
    /// <remarks>
    /// The tool step reads this as a value and never infers it from a missing CA. A real cluster registered without
    /// its CA is refused: reached unverified, whatever answers at its address would receive the rollout.
    /// </remarks>
    /// <param name="issuedBy">The CA of the cluster that issued the credential, if the target is reached there.</param>
    private static (string? CertificateAuthority, bool SkipsVerification) ServerTrust(
        KubernetesClusterConnection connection,
        string targetName,
        string? issuedBy = null)
    {
        if ((connection.CertificateAuthority ?? issuedBy) is { } authority)
            return (authority, false);

        if (connection.IsEmulated)
            return (null, true);

        throw new OrchestratorDomainException(
            $"'{targetName}' names no certificate authority, so nothing could verify the API server it points "
            + "at. Give the target its certificateAuthority — the cluster's CA, base64 — or a whole kubeconfig "
            + "that carries one.");
    }

    private static AwsSession Session(ExecutionTarget target, AwsSessionKeys? keys, DateTimeOffset expiresAt) =>
        new(keys,
            (target.Connection as AwsAccountConnection)?.Partition.DefaultRegion(),
            target.Connection.EmulatorUrl,
            target.Connection is AwsAccountConnection { UsePathStyle: true },
            expiresAt);

    private DateTimeOffset Expiry(TimeSpan requestedLifetime) => clock.GetUtcNow().Add(requestedLifetime);
}
