using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Platform.Credentials;

/// <summary>
/// Where a credential registered with a target was issued: the target's emulator, or its server and CA.
/// </summary>
public sealed record CredentialIssuer(string? EmulatorUrl = null, string? ServerUrl = null, string? CertificateAuthority = null);

/// <summary>
/// A credential that is being written in a sheet: its type's fields and its secret. It is sent as its type's member of
/// the credential input. There is one class for each type the Portal registers, and that type's fields component edits
/// it.
/// </summary>
public abstract class CredentialDraft
{
    /// <summary>
    /// Its type. It is also the member it is sent as, and the name the server uses as the key of its errors.
    /// </summary>
    public abstract string Type { get; }

    public abstract CredentialInput ToInput();

    /// <summary>For a rotation, fills every field but the secret from who it authenticates as now.</summary>
    public virtual void Load(ICredentialIdentityFields current) { }

    /// <summary>
    /// Takes where it was issued from the target that it is registered with. The target's sheet asks for that once.
    /// </summary>
    public virtual void IssuedAt(CredentialIssuer issuer) { }

    /// <summary>A value as it is sent: trimmed, and null when it is empty or only spaces.</summary>
    protected static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A required value as it is sent: empty when left empty, so the server's refusal names it.</summary>
    protected static string Given(string? value) => Trimmed(value) ?? string.Empty;
}

public sealed class HttpsTokenDraft : CredentialDraft
{
    public override string Type => CredentialForm.HttpsToken;

    public string? Url { get; set; }
    public string? Username { get; set; }
    public string? Token { get; set; }

    public override CredentialInput ToInput() => new()
    {
        HttpsToken = new HttpsTokenInput { Username = Given(Username), Url = Given(Url), Token = Token ?? string.Empty }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IHttpsTokenIdentityFields https)
            (Url, Username) = (https.Url, https.Username);
    }
}

public sealed class SshKeyDraft : CredentialDraft
{
    public override string Type => CredentialForm.SshKey;

    public string? Host { get; set; }
    public string? User { get; set; }
    public string? HostKeyFingerprint { get; set; }
    public string? PrivateKey { get; set; }
    public string? Passphrase { get; set; }

    public override CredentialInput ToInput() => new()
    {
        SshKey = new SshKeyInput
        {
            Host = Given(Host),
            HostKeyFingerprint = Given(HostKeyFingerprint),
            PrivateKey = PrivateKey ?? string.Empty,
            User = Trimmed(User),
            Passphrase = string.IsNullOrEmpty(Passphrase) ? null : Passphrase
        }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is ISshKeyIdentityFields ssh)
            (Host, User, HostKeyFingerprint) = (ssh.Host, ssh.User, ssh.HostKeyFingerprint);
    }
}

public sealed class GitHubAppDraft : CredentialDraft
{
    public override string Type => CredentialForm.GitHubApp;

    public string? AppId { get; set; }
    public string? ApiUrl { get; set; }
    public string? PrivateKey { get; set; }

    public override CredentialInput ToInput() => new()
    {
        GitHubApp = new GitHubAppInput { AppId = Given(AppId), PrivateKey = PrivateKey ?? string.Empty, ApiUrl = Trimmed(ApiUrl) }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IGitHubAppIdentityFields app)
            (AppId, ApiUrl) = (app.AppId, app.ApiUrl);
    }
}

public sealed class AwsAccessKeyDraft : CredentialDraft
{
    public override string Type => CredentialForm.AwsAccessKey;

    public string? AccessKeyId { get; set; }

    /// <summary>
    /// The partition it was issued in. Null leaves the choice to the server, which uses the commercial partition or the
    /// target's.
    /// </summary>
    public string? Partition { get; set; }

    public string? EmulatorUrl { get; set; }
    public string? SecretAccessKey { get; set; }

    public override CredentialInput ToInput() => new()
    {
        AwsAccessKey = new AwsAccessKeyInput
        {
            AccessKeyId = Given(AccessKeyId),
            SecretAccessKey = SecretAccessKey ?? string.Empty,
            Partition = Trimmed(Partition),
            EmulatorUrl = Trimmed(EmulatorUrl)
        }
    };

    // Not its partition: a rotation keeps the one it was issued in.
    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IAwsAccessKeyIdentityFields key)
            (AccessKeyId, EmulatorUrl) = (key.AccessKeyId, key.EmulatorUrl);
    }

    public override void IssuedAt(CredentialIssuer issuer) => EmulatorUrl = issuer.EmulatorUrl;
}

public sealed class AwsRoleDraft : CredentialDraft
{
    public override string Type => CredentialForm.AwsRole;

    public string? RoleArn { get; set; }
    public string? ExternalId { get; set; }
    public string? EmulatorUrl { get; set; }

    public override CredentialInput ToInput() => new()
    {
        AwsRole = new AwsRoleInput { RoleArn = Given(RoleArn), ExternalId = Trimmed(ExternalId), EmulatorUrl = Trimmed(EmulatorUrl) }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IAwsRoleIdentityFields role)
            (RoleArn, ExternalId, EmulatorUrl) = (role.RoleArn, role.ExternalId, role.EmulatorUrl);
    }

    public override void IssuedAt(CredentialIssuer issuer) => EmulatorUrl = issuer.EmulatorUrl;
}

public sealed class AwsAmbientDraft : CredentialDraft
{
    public override string Type => CredentialForm.AwsAmbient;

    /// <inheritdoc cref="AwsAccessKeyDraft.Partition"/>
    public string? Partition { get; set; }

    public string? EmulatorUrl { get; set; }

    public override CredentialInput ToInput() => new()
    {
        AwsAmbient = new AwsAmbientInput { Partition = Trimmed(Partition), EmulatorUrl = Trimmed(EmulatorUrl) }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IAwsAmbientIdentityFields ambient)
            EmulatorUrl = ambient.EmulatorUrl;
    }

    public override void IssuedAt(CredentialIssuer issuer) => EmulatorUrl = issuer.EmulatorUrl;
}

public sealed class KubeConfigDraft : CredentialDraft
{
    public override string Type => CredentialForm.KubeConfig;

    public string? Kubeconfig { get; set; }

    public override CredentialInput ToInput() => new()
    {
        KubeConfig = new KubeConfigInput { Kubeconfig = Kubeconfig ?? string.Empty }
    };
}

public sealed class KubeTokenDraft : CredentialDraft
{
    public override string Type => CredentialForm.KubeToken;

    public string? ServerUrl { get; set; }
    public string? CertificateAuthority { get; set; }
    public string? Token { get; set; }

    public override CredentialInput ToInput() => new()
    {
        KubeToken = new KubeTokenInput
        {
            ServerUrl = Given(ServerUrl),
            Token = Token ?? string.Empty,
            CertificateAuthority = Trimmed(CertificateAuthority)
        }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IKubeTokenIdentityFields token)
            (ServerUrl, CertificateAuthority) = (token.ServerUrl, token.CertificateAuthority);
    }

    public override void IssuedAt(CredentialIssuer issuer) =>
        (ServerUrl, CertificateAuthority) = (issuer.ServerUrl, issuer.CertificateAuthority);
}

public sealed class KubeClientCertificateDraft : CredentialDraft
{
    public override string Type => CredentialForm.KubeClientCertificate;

    public string? Certificate { get; set; }
    public string? ServerUrl { get; set; }
    public string? CertificateAuthority { get; set; }
    public string? PrivateKey { get; set; }

    public override CredentialInput ToInput() => new()
    {
        KubeClientCertificate = new KubeClientCertificateInput
        {
            Certificate = Given(Certificate),
            ServerUrl = Given(ServerUrl),
            PrivateKey = PrivateKey ?? string.Empty,
            CertificateAuthority = Trimmed(CertificateAuthority)
        }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IKubeClientCertificateIdentityFields certificate)
        {
            (Certificate, ServerUrl, CertificateAuthority) =
                (certificate.Certificate, certificate.ServerUrl, certificate.CertificateAuthority);
        }
    }

    public override void IssuedAt(CredentialIssuer issuer) =>
        (ServerUrl, CertificateAuthority) = (issuer.ServerUrl, issuer.CertificateAuthority);
}

public sealed class CloudflareApiTokenDraft : CredentialDraft
{
    public override string Type => CredentialForm.CloudflareApiToken;

    /// <summary>The account that owns it. Null for a token that a user owns.</summary>
    public string? AccountId { get; set; }

    public string? Token { get; set; }

    public override CredentialInput ToInput() => new()
    {
        CloudflareApiToken = new CloudflareApiTokenInput { AccountId = Trimmed(AccountId), Token = Token ?? string.Empty }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is ICloudflareApiTokenIdentityFields cloudflare)
            AccountId = cloudflare.AccountId;
    }
}

public sealed class AzureServicePrincipalDraft : CredentialDraft
{
    public override string Type => CredentialForm.AzureServicePrincipal;

    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? EmulatorUrl { get; set; }
    public string? ClientSecret { get; set; }

    public override CredentialInput ToInput() => new()
    {
        AzureServicePrincipal = new AzureServicePrincipalInput
        {
            TenantId = Given(TenantId),
            ClientId = Given(ClientId),
            ClientSecret = ClientSecret ?? string.Empty,
            EmulatorUrl = Trimmed(EmulatorUrl)
        }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IAzureServicePrincipalIdentityFields principal)
            (TenantId, ClientId, EmulatorUrl) = (principal.TenantId, principal.ClientId, principal.EmulatorUrl);
    }

    public override void IssuedAt(CredentialIssuer issuer) => EmulatorUrl = issuer.EmulatorUrl;
}

public sealed class AzureAmbientDraft : CredentialDraft
{
    public override string Type => CredentialForm.AzureAmbient;

    /// <summary>An attached identity's client id. Null for the Worker's own identity.</summary>
    public string? ClientId { get; set; }

    public string? TenantId { get; set; }

    public override CredentialInput ToInput() => new()
    {
        AzureAmbient = new AzureAmbientInput { ClientId = Trimmed(ClientId), TenantId = Trimmed(TenantId) }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IAzureAmbientIdentityFields ambient)
            (ClientId, TenantId) = (ambient.IdentityClientId, ambient.IdentityTenantId);
    }
}

public sealed class GcpServiceAccountKeyDraft : CredentialDraft
{
    public override string Type => CredentialForm.GcpServiceAccountKey;

    /// <summary>The key's whole JSON file. The server reads the account and its universe from it.</summary>
    public string? Key { get; set; }

    public string? EmulatorUrl { get; set; }

    public override CredentialInput ToInput() => new()
    {
        GcpServiceAccountKey = new GcpServiceAccountKeyInput { Key = Key ?? string.Empty, EmulatorUrl = Trimmed(EmulatorUrl) }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IGcpServiceAccountKeyIdentityFields key)
            EmulatorUrl = key.EmulatorUrl;
    }

    public override void IssuedAt(CredentialIssuer issuer) => EmulatorUrl = issuer.EmulatorUrl;
}

public sealed class GcpImpersonationDraft : CredentialDraft
{
    public override string Type => CredentialForm.GcpImpersonation;

    public string? ServiceAccount { get; set; }

    /// <summary>A sovereign cloud's universe; Google's own when empty.</summary>
    public string? UniverseDomain { get; set; }

    public string? EmulatorUrl { get; set; }

    public override CredentialInput ToInput() => new()
    {
        GcpImpersonation = new GcpImpersonationInput
        {
            ServiceAccount = Given(ServiceAccount),
            UniverseDomain = Trimmed(UniverseDomain),
            EmulatorUrl = Trimmed(EmulatorUrl)
        }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IGcpImpersonationIdentityFields impersonation)
        {
            (ServiceAccount, UniverseDomain, EmulatorUrl) =
                (impersonation.ServiceAccount, impersonation.UniverseDomain, impersonation.EmulatorUrl);
        }
    }

    public override void IssuedAt(CredentialIssuer issuer) => EmulatorUrl = issuer.EmulatorUrl;
}

public sealed class GcpAmbientDraft : CredentialDraft
{
    public override string Type => CredentialForm.GcpAmbient;

    /// <summary>A sovereign cloud's universe; Google's own when empty.</summary>
    public string? UniverseDomain { get; set; }

    public override CredentialInput ToInput() => new()
    {
        GcpAmbient = new GcpAmbientInput { UniverseDomain = Trimmed(UniverseDomain) }
    };

    public override void Load(ICredentialIdentityFields current)
    {
        if (current is IGcpAmbientIdentityFields ambient)
            UniverseDomain = ambient.UniverseDomain;
    }
}
