using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Infrastructure.Transcripts;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>
/// A documentation snapshot's files, encrypted, beside the transcripts on the same volume, bucket or container: one
/// folder per documentation and, in it, one per read (ADR013).
/// </summary>
/// <remarks>
/// Encrypted as a transcript is, with its protector, because a team's private repository is no more public for being
/// copied here.
/// </remarks>
internal sealed class DocumentationStore(ITranscriptObjects objects, TranscriptProtector protector) : IDocumentationStore
{
    public Task WriteAsync(Guid documentationId, Guid readId, int index, byte[] content, CancellationToken ct = default) =>
        objects.PutAsync(Key(documentationId, readId, index), protector.Protect(content), ct);

    public async Task<byte[]?> ReadAsync(Guid documentationId, Guid readId, int index, CancellationToken ct = default) =>
        await objects.GetAsync(objects.Location, Key(documentationId, readId, index), ct) is { } stored
            ? protector.Unprotect(stored)
            : null;

    public async Task RemoveAllButAsync(Guid documentationId, IReadOnlyCollection<Guid> keep, CancellationToken ct = default)
    {
        var folder = Folder(documentationId);
        var kept = keep.Select(read => read.ToString("N")).ToHashSet(StringComparer.Ordinal);

        var reads = (await objects.ListAsync(objects.Location, folder, ct))
            .Select(key => key[folder.Length..].Split('/')[0])
            .Where(read => read.Length > 0 && !kept.Contains(read))
            .Distinct(StringComparer.Ordinal);

        foreach (var read in reads)
            await objects.DeleteAsync(objects.Location, $"{folder}{read}/", ct);
    }

    private string Folder(Guid documentationId) => $"{objects.KeyPrefix}documentation/{documentationId:N}/";

    private string Key(Guid documentationId, Guid readId, int index) =>
        $"{Folder(documentationId)}{readId:N}/{index}";
}
