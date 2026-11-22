using System.Text.Json;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;
using Microsoft.AspNetCore.DataProtection;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>
/// Encrypts a credential's material with the Orchestrator's key ring, under the credentials' purpose.
/// </summary>
internal sealed class CredentialProtector(IDataProtectionProvider provider, TimeProvider clock) : ICredentialProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector(ICredentialProtector.Purpose);

    public ProtectedSecret Protect(CredentialMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);

        return new ProtectedSecret(
            _protector.Protect(JsonSerializer.Serialize(material)), ICredentialProtector.Purpose, clock.GetUtcNow());
    }

    public CredentialMaterial Unprotect(ProtectedSecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);

        if (!string.Equals(secret.Purpose, ICredentialProtector.Purpose, StringComparison.Ordinal))
        {
            throw new OrchestratorDomainException(
                $"This credential was protected under '{secret.Purpose}', which this platform cannot read. It has "
                + "to be re-entered.");
        }

        string plaintext;

        try
        {
            plaintext = _protector.Unprotect(secret.Ciphertext);
        }
        catch (System.Security.Cryptography.CryptographicException error)
        {
            throw new OrchestratorDomainException(
                "This credential could not be decrypted, which usually means the Data Protection key ring it was "
                + $"written under is gone. It has to be re-entered. ({error.Message})");
        }

        // A token written before credentials carried more than one secret was stored as itself rather than as
        // material. Read back as the token it is, so adding types did not orphan every credential before it.
        return plaintext.StartsWith('{')
            ? JsonSerializer.Deserialize<CredentialMaterial>(plaintext)
                ?? throw new OrchestratorDomainException("This credential decrypted to nothing.")
            : new CredentialMaterial(Token: plaintext);
    }
}
