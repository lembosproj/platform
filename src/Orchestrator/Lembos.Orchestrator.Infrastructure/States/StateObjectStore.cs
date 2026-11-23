using System.Security.Cryptography;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.AspNetCore.DataProtection;

namespace Lembos.Orchestrator.Infrastructure.States;

/// <summary>
/// Each version of kept state as an immutable, encrypted object, in the same store as the transcripts: a volume, a
/// bucket or a container (ADR013).
/// </summary>
/// <remarks>
/// State holds every attribute of every resource, including those a module marked sensitive. So it is encrypted under
/// a purpose of its own, and read access to the volume, the bucket or the container is not read access to the state. Each version has
/// a new key, so a write never replaces what a version already named.
/// </remarks>
internal sealed class StateObjectStore(ITranscriptObjects objects, IDataProtectionProvider provider) : IStateObjectStore
{
    /// <summary>Changing it makes every kept state unreadable.</summary>
    internal const string Purpose = "Lembos.Orchestrator.TerraformState";

    /// <summary>Beside the transcripts' own folders, which are named for their steps.</summary>
    private const string Folder = "states/";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public async Task<string> PutAsync(Guid stateFileId, byte[] content, CancellationToken ct = default)
    {
        var key = $"{Folder}{stateFileId:N}/{Guid.CreateVersion7():N}";

        await objects.PutAsync(key, _protector.Protect(content), ct);
        return $"{objects.Scheme}:{objects.Location}:{key}";
    }

    public async Task<byte[]?> GetAsync(string objectKey, CancellationToken ct = default)
    {
        var (location, key) = Parse(objectKey);

        if (await objects.GetAsync(location, key, ct) is not { } ciphertext)
            return null;

        try
        {
            return _protector.Unprotect(ciphertext);
        }
        catch (CryptographicException error)
        {
            throw new OrchestratorDomainException(
                "This state could not be decrypted, which usually means the Data Protection key ring it was written "
                + $"under is gone. ({error.Message})");
        }
    }

    public Task DeleteAsync(string objectKey, CancellationToken ct = default)
    {
        var (location, key) = Parse(objectKey);
        return objects.DeleteAsync(location, key, ct);
    }

    /// <summary>
    /// Where a reference says its object is. A reference to a store other than the one configured now is refused,
    /// because that store cannot be reached.
    /// </summary>
    private (string Location, string Key) Parse(string objectKey)
    {
        var parts = objectKey.Split(':', 3);

        if (parts.Length != 3 || parts[0] != objects.Scheme)
        {
            throw new OrchestratorDomainException(
                $"This state is kept in {parts[0]} storage, and the platform keeps transcripts and state in "
                + $"{objects.Scheme} storage now.");
        }

        return (parts[1], parts[2]);
    }
}
