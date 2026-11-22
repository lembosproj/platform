using System.Security.Cryptography;
using Lembos.Orchestrator.Domain.Exceptions;
using Microsoft.AspNetCore.DataProtection;

namespace Lembos.Orchestrator.Infrastructure.Transcripts;

/// <summary>
/// Encrypts transcript text at rest, with the key ring the credential protectors use, under a purpose of its own.
/// </summary>
/// <remarks>
/// A transcript holds whatever a tool printed, such as a provider's error that quotes a connection string. So read
/// access to a table or a bucket must not be read access to the transcript.
/// </remarks>
internal sealed class TranscriptProtector(IDataProtectionProvider provider)
{
    /// <summary>Changing it makes every kept transcript unreadable.</summary>
    internal const string Purpose = "Lembos.Orchestrator.Transcripts";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public byte[] Protect(byte[] plaintext) => _protector.Protect(plaintext);

    public byte[] Unprotect(byte[] ciphertext)
    {
        try
        {
            return _protector.Unprotect(ciphertext);
        }
        catch (CryptographicException error)
        {
            throw new OrchestratorDomainException(
                "This transcript could not be decrypted, which usually means the Data Protection key ring it was "
                + $"written under is gone. ({error.Message})");
        }
    }
}
