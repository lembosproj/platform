using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>
/// A credential's secret, decrypted from its row or, for one the installation declares, read from the configuration
/// this process holds. Both brokers use it, so a target's session and a source's fetch read it the same way.
/// </summary>
internal sealed class CredentialSecrets(ICredentialProtector protector, IInstallationCredentialSecrets installation)
{
    /// <returns>Null for a type that holds no secret.</returns>
    /// <exception cref="CredentialRefusedException">When a declared credential has no secret configured.</exception>
    public CredentialMaterial? Of(Credential credential)
    {
        if (!credential.Identity.HoldsSecret)
            return null;

        return credential.Origin switch
        {
            PortalOrigin { Secret: { } stored } => protector.Unprotect(stored),
            InstallationOrigin => installation.MaterialOf(credential)
                ?? throw new CredentialRefusedException(
                    VerificationStatus.Misconfigured,
                    $"'{credential.Name}' is declared by the installation, and its configuration holds no secret for it "
                    + $"(credential-{credential.Name.Name}-secret)."),
            _ => throw new CredentialRefusedException(
                VerificationStatus.Misconfigured, $"'{credential.Name}' holds no secret, though {Article.Before(credential.Type)} needs one.")
        };
    }

    /// <summary>A signing key's previous secret after a rotation, while it still signs. Null otherwise.</summary>
    public CredentialMaterial? RetiringOf(SigningKeyCredential key, DateTimeOffset now) =>
        key.Retiring is { } retiring && retiring.SignsAt(now) ? protector.Unprotect(retiring.Secret) : null;
}
