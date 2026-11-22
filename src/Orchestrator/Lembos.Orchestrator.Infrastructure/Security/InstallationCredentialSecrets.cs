using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>The installation's credential secrets, read from configuration at startup and held in memory.</summary>
/// <remarks>
/// Never written to the database, so a backup, a replica or a restore of it holds none of them. To rotate one, change
/// the configuration and restart.
/// </remarks>
internal sealed class InstallationCredentialSecrets(CredentialsConfig config) : IInstallationCredentialSecrets
{
    public CredentialMaterial? MaterialOf(Credential credential) =>
        credential.IsDeclared
        && config.Installation.TryGetValue(credential.Name.Name, out var declared)
        && !string.IsNullOrWhiteSpace(declared.Secret)
            ? CredentialMaterial.For(credential.Identity, declared.Secret, passphrase: null)
            : null;
}
