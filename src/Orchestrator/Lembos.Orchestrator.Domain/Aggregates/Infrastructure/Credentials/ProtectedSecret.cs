using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;

/// <summary>A credential's secret as the platform holds it: ciphertext and nothing else.</summary>
/// <remarks>
/// The domain never sees a plaintext credential. Encryption happens above it, against <c>IDataProtectionProvider</c>.
/// This keeps the domain free of a framework dependency, and keeps a plaintext secret out of every log, exception
/// message and debugger view that can reach an aggregate.
/// <para>
/// <see cref="Purpose"/> is kept with the ciphertext because Data Protection purposes are part of the key derivation.
/// Material protected under one purpose cannot be unprotected under another.
/// </para>
/// </remarks>
public sealed class ProtectedSecret : ValueObject
{
    /// <summary>The protected payload, base64-encoded.</summary>
    public string Ciphertext { get; private set; } = null!;

    /// <summary>The Data Protection purpose it was protected under.</summary>
    public string Purpose { get; private set; } = null!;

    /// <summary>When this material was last written.</summary>
    /// <remarks>
    /// The one thing about a credential that is safe to show. Without it, a rotation policy could not be checked
    /// without decrypting, and nobody should decrypt to show a list.
    /// </remarks>
    public DateTimeOffset RotatedAt { get; private set; }

    // EF Core
    private ProtectedSecret() { }

    public ProtectedSecret(string ciphertext, string purpose, DateTimeOffset rotatedAt)
    {
        if (string.IsNullOrWhiteSpace(ciphertext))
            throw new OrchestratorDomainException("Protected material cannot be empty.");
        if (string.IsNullOrWhiteSpace(purpose))
            throw new OrchestratorDomainException("Protected material must record its purpose.");

        Ciphertext = ciphertext;
        Purpose = purpose.Trim();
        RotatedAt = rotatedAt;
    }

    /// <summary>Reveals nothing, so a string interpolation cannot leak the secret.</summary>
    public override string ToString() => "[protected]";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Ciphertext;
        yield return Purpose;
        yield return RotatedAt;
    }
}
