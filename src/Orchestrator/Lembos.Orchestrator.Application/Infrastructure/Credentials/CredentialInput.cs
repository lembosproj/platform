using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Infrastructure.Credentials;

// ── Inputs ──
//
// A credential on the way in: an object with exactly one member set, named for its type — `{ awsRole: { roleArn } }`
// — holding that type's fields and the secret it proves them with, named for what it is. A type that holds no secret
// has no field for one. The schema says so with @oneOf, configured in the GraphQL project because this layer
// references no transport; the mapping below refuses any other count as well, for a caller that is not GraphQL.
//
// Only the types the Portal registers have a member. An Entra app for the directory, GitLab, Okta, Slack, Teams and the
// mail relay are the installation's to declare, and a signing key is made with its webhook.

/// <summary>A credential as a caller gives it: exactly one member set, named for the credential's type.</summary>
public sealed record CredentialInput(
    HttpsTokenInput? HttpsToken = null,
    SshKeyInput? SshKey = null,
    GitHubAppInput? GitHubApp = null,
    AwsAccessKeyInput? AwsAccessKey = null,
    AwsRoleInput? AwsRole = null,
    AwsAmbientInput? AwsAmbient = null,
    KubeConfigInput? KubeConfig = null,
    KubeTokenInput? KubeToken = null,
    KubeClientCertificateInput? KubeClientCertificate = null,
    CloudflareApiTokenInput? CloudflareApiToken = null,
    AzureServicePrincipalInput? AzureServicePrincipal = null,
    AzureAmbientInput? AzureAmbient = null,
    GcpServiceAccountKeyInput? GcpServiceAccountKey = null,
    GcpImpersonationInput? GcpImpersonation = null,
    GcpAmbientInput? GcpAmbient = null);

/// <param name="Url">
/// The host that issued it, such as https://github.com or https://ghcr.io. It is checked there.
/// </param>
/// <param name="Token">The token or password.</param>
public sealed record HttpsTokenInput(string Username, string Url, string Token);

/// <param name="Host">The host it authenticates to, with its port when not 22.</param>
/// <param name="HostKeyFingerprint">The SSH host key the server must present, as <c>SHA256:…</c>.</param>
/// <param name="PrivateKey">The private key, PEM or OpenSSH format.</param>
/// <param name="User">The SSH user — <c>git</c> when none is given.</param>
/// <param name="Passphrase">The key's passphrase, when it has one.</param>
public sealed record SshKeyInput(
    string Host,
    string HostKeyFingerprint,
    string PrivateKey,
    string? User = null,
    string? Passphrase = null);

/// <param name="PrivateKey">The app's private key, PEM.</param>
/// <param name="ApiUrl">Only for GitHub Enterprise Server. The github.com API is used when none is given.</param>
public sealed record GitHubAppInput(string AppId, string PrivateKey, string? ApiUrl = null);

/// <param name="Partition">
/// The AWS partition it was issued in. When none is given, it is a target's partition, or <c>aws</c>.
/// </param>
/// <param name="EmulatorUrl">An emulator that the credential's check asks instead of AWS. None for AWS itself.</param>
public sealed record AwsAccessKeyInput(
    string AccessKeyId,
    string SecretAccessKey,
    string? Partition = null,
    string? EmulatorUrl = null);

/// <summary>A role holds no secret: its trust policy is what lets the platform in.</summary>
/// <param name="ExternalId">The external id the role's trust policy asks for, when it asks for one.</param>
public sealed record AwsRoleInput(string RoleArn, string? ExternalId = null, string? EmulatorUrl = null);

/// <summary>The worker's own identity. It holds no secret, and its fields only say where it is.</summary>
public sealed record AwsAmbientInput(string? Partition = null, string? EmulatorUrl = null);

/// <param name="Kubeconfig">The whole kubeconfig. It names its cluster itself.</param>
public sealed record KubeConfigInput(string Kubeconfig);

/// <param name="ServerUrl">The cluster API server that issued it.</param>
/// <param name="Token">The service account's bearer token.</param>
/// <param name="CertificateAuthority">The server's CA, base64 PEM, when no public CA signed its certificate.</param>
public sealed record KubeTokenInput(string ServerUrl, string Token, string? CertificateAuthority = null);

/// <param name="Certificate">The client certificate, PEM.</param>
/// <param name="PrivateKey">The certificate's private key, PEM.</param>
public sealed record KubeClientCertificateInput(
    string Certificate,
    string ServerUrl,
    string PrivateKey,
    string? CertificateAuthority = null);

/// <param name="Token">The API token, as Cloudflare showed it once when it was made.</param>
/// <param name="AccountId">The account that owns the token. None for a token that a user owns.</param>
public sealed record CloudflareApiTokenInput(string Token, string? AccountId = null);

/// <param name="TenantId">The tenant its app is in: its id, or a domain such as contoso.onmicrosoft.com.</param>
/// <param name="ClientId">Its app's client id.</param>
/// <param name="ClientSecret">The app's client secret.</param>
/// <param name="EmulatorUrl">
/// An emulator that the credential's check asks instead of Entra and Azure. None for Azure itself.
/// </param>
public sealed record AzureServicePrincipalInput(
    string TenantId,
    string ClientId,
    string ClientSecret,
    string? EmulatorUrl = null);

/// <summary>A managed identity holds no secret: Azure issues its tokens to the worker it is attached to.</summary>
/// <param name="ClientId">An attached identity's client id. None for the worker's own identity.</param>
/// <param name="TenantId">The tenant it is in, when the worker's environment does not name one.</param>
public sealed record AzureAmbientInput(string? ClientId = null, string? TenantId = null);

/// <summary>
/// A service account's key, given as the file that Google gave. The account it is for and its universe are read from
/// the file, so nothing typed beside it can disagree with the key.
/// </summary>
/// <param name="Key">The key's JSON file, as Google gave it once when the key was made.</param>
/// <param name="EmulatorUrl">
/// An emulator that the credential's check asks instead of Google. None for Google itself.
/// </param>
public sealed record GcpServiceAccountKeyInput(string Key, string? EmulatorUrl = null);

/// <summary>
/// An impersonated service account holds no secret. Google issues its tokens to the Orchestrator's own Google identity.
/// </summary>
/// <param name="ServiceAccount">The email of the service account to impersonate.</param>
/// <param name="UniverseDomain">The universe the account is in. Google's own universe when none is given.</param>
/// <param name="EmulatorUrl">
/// An emulator that the credential's check asks instead of Google. None for Google itself.
/// </param>
public sealed record GcpImpersonationInput(string ServiceAccount, string? UniverseDomain = null, string? EmulatorUrl = null);

/// <summary>The worker's own Google identity holds no secret: Google issues its tokens to the worker itself.</summary>
/// <param name="UniverseDomain">The universe the worker runs in. Google's own universe when none is given.</param>
public sealed record GcpAmbientInput(string? UniverseDomain = null);

/// <summary>
/// Turns a credential from a request into its identity and its secret. The identity's own factory makes the identity.
/// So a field refused here is refused for the same reason, and in the same words, as a field that the installation's
/// configuration declares.
/// </summary>
internal static class CredentialInputMapping
{
    /// <summary>Who <paramref name="input"/> authenticates as, and the secret it proves that with.</summary>
    /// <param name="cloud">
    /// Where the credential was issued, when the input does not say. For a credential registered with a target, it is
    /// the target's partition. For a rotation, it is the credential's own.
    /// </param>
    internal static (CredentialIdentity Identity, string? Secret, string? Passphrase) ToCredential(
        CredentialInput? input,
        string? cloud = null) =>
        One(input) switch
        {
            { HttpsToken: { } https } => (
                CredentialIdentity.For(CredentialType.HttpsToken, username: https.Username, url: https.Url),
                https.Token, null),
            { SshKey: { } ssh } => (
                CredentialIdentity.For(
                    CredentialType.SshKey, username: ssh.User, hostKeyFingerprint: ssh.HostKeyFingerprint, host: ssh.Host),
                ssh.PrivateKey, ssh.Passphrase),
            { GitHubApp: { } app } => (
                CredentialIdentity.For(CredentialType.GitHubApp, appId: app.AppId, apiUrl: app.ApiUrl),
                app.PrivateKey, null),
            { AwsAccessKey: { } key } => (
                CredentialIdentity.For(
                    CredentialType.AwsAccessKey, username: key.AccessKeyId, emulatorUrl: key.EmulatorUrl,
                    cloud: key.Partition ?? cloud),
                key.SecretAccessKey, null),
            { AwsRole: { } role } => (
                CredentialIdentity.For(
                    CredentialType.AwsRole, roleArn: role.RoleArn, externalId: role.ExternalId,
                    emulatorUrl: role.EmulatorUrl, cloud: cloud),
                null, null),
            { AwsAmbient: { } ambient } => (
                CredentialIdentity.For(
                    CredentialType.AwsAmbient, emulatorUrl: ambient.EmulatorUrl, cloud: ambient.Partition ?? cloud),
                null, null),
            { KubeConfig: { } kubeconfig } => (
                CredentialIdentity.For(CredentialType.KubeConfig), kubeconfig.Kubeconfig, null),
            { KubeToken: { } token } => (
                CredentialIdentity.For(
                    CredentialType.KubeToken, serverUrl: token.ServerUrl,
                    certificateAuthority: token.CertificateAuthority),
                token.Token, null),
            { KubeClientCertificate: { } certificate } => (
                CredentialIdentity.For(
                    CredentialType.KubeClientCertificate, clientCertificate: certificate.Certificate,
                    serverUrl: certificate.ServerUrl, certificateAuthority: certificate.CertificateAuthority),
                certificate.PrivateKey, null),
            { CloudflareApiToken: { } cloudflare } => (
                CredentialIdentity.For(CredentialType.CloudflareApiToken, accountId: cloudflare.AccountId),
                cloudflare.Token, null),
            { AzureServicePrincipal: { } principal } => (
                CredentialIdentity.For(
                    CredentialType.AzureServicePrincipal, tenantId: principal.TenantId, appId: principal.ClientId,
                    emulatorUrl: principal.EmulatorUrl),
                principal.ClientSecret, null),
            { AzureAmbient: { } ambient } => (
                CredentialIdentity.For(CredentialType.AzureAmbient, appId: ambient.ClientId, tenantId: ambient.TenantId),
                null, null),
            { GcpServiceAccountKey: { } key } => (
                GcpServiceAccountKeyIdentity.For(GcpServiceAccountKey.Read(key.Key), key.EmulatorUrl), key.Key, null),
            { GcpImpersonation: { } impersonation } => (
                CredentialIdentity.For(
                    CredentialType.GcpImpersonation, serviceAccount: impersonation.ServiceAccount,
                    cloud: impersonation.UniverseDomain ?? cloud, emulatorUrl: impersonation.EmulatorUrl),
                null, null),
            { GcpAmbient: { } ambient } => (
                CredentialIdentity.For(CredentialType.GcpAmbient, cloud: ambient.UniverseDomain ?? cloud), null, null),
            _ => throw new InvalidOperationException("One member is set; it was counted.")
        };

    private static CredentialInput One(CredentialInput? input)
    {
        var given = input is null
            ? 0
            : new object?[]
                {
                    input.HttpsToken, input.SshKey, input.GitHubApp, input.AwsAccessKey, input.AwsRole, input.AwsAmbient,
                    input.KubeConfig, input.KubeToken, input.KubeClientCertificate, input.CloudflareApiToken,
                    input.AzureServicePrincipal, input.AzureAmbient, input.GcpServiceAccountKey, input.GcpImpersonation,
                    input.GcpAmbient
                }
                .Count(member => member is not null);

        return given == 1
            ? input!
            : throw new OrchestratorDomainException(
                "A credential is given as one type — httpsToken, sshKey, gitHubApp, awsAccessKey, awsRole, awsAmbient, "
                + "kubeConfig, kubeToken, kubeClientCertificate, cloudflareApiToken, azureServicePrincipal, azureAmbient, "
                + "gcpServiceAccountKey, gcpImpersonation or gcpAmbient — "
                + $"and {(given == 0 ? "none was given" : $"{given} were given")}.");
    }
}
