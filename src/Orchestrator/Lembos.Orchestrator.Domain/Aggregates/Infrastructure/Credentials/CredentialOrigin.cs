namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>
/// Where a credential is declared, which decides who may change it and where its secret is kept: registered in the
/// Portal, or declared in the installation's configuration (ADR018).
/// </summary>
/// <remarks>A credential keeps its origin for its life.</remarks>
public abstract record CredentialOrigin
{
    private protected CredentialOrigin() { }
}

/// <summary>Registered in the Portal, and managed there by its owning group.</summary>
/// <param name="Secret">
/// The token, the app's private key or the SSH key, as ciphertext; never readable through the API. Null for a type
/// that proves nothing with a secret, such as a role, the ambient identity or a mail relay with no login.
/// </param>
public sealed record PortalOrigin(ProtectedSecret? Secret) : CredentialOrigin
{
    /// <summary>When the secret was last written; none for a type that holds no secret.</summary>
    public DateTimeOffset? RotatedAt => Secret?.RotatedAt;
}

/// <summary>
/// Declared in the installation's configuration, reconciled on every start, and changed only there. Its secret is never
/// written here: the Orchestrator holds it in memory from that configuration.
/// </summary>
public sealed record InstallationOrigin : CredentialOrigin;
