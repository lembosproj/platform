using System.Text;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>Renders a page of the snapshot shown now, from the Markdown and images the store keeps.</summary>
/// <remarks>
/// Rendered on every read rather than when the snapshot is kept, so a change to what Lembos allows applies to every
/// page at once, with no read again.
/// </remarks>
internal sealed class DocumentationPages(IDocumentationReader documentation, IDocumentationStore store) : IDocumentationPages
{
    public async Task<DocumentationPageContentModel?> ReadPageAsync(
        Guid documentationId,
        string? path,
        string? pageHref,
        CancellationToken ct = default)
    {
        if (await documentation.GetByIdAsync(documentationId, ct) is not { Snapshot: { } snapshot } found)
            return null;

        var page = path is null ? snapshot.FirstPage : snapshot.Find(path);

        if (page is not { IsPage: true })
            return null;

        var content = await store.ReadAsync(found.Id, snapshot.ReadId, page.Index, ct)
                      ?? throw new OrchestratorDomainException(
                          $"The page {page.Path} is listed, and its content is no longer kept. Read the documentation again.");

        var parsed = MarkdownPage.Parse(
            Encoding.UTF8.GetString(content).TrimStart('﻿'),
            page.Path,
            snapshot.Source.Folder,
            other => snapshot.Find(other) is { IsPage: true },
            other => snapshot.Find(other) is { IsPage: false },
            pageHref);

        var images = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var imagePath in parsed.ImagePaths)
        {
            if (snapshot.Find(imagePath) is { } image
                && await store.ReadAsync(found.Id, snapshot.ReadId, image.Index, ct) is { } bytes)
                images[imagePath] = $"data:{ContentTypeOf(imagePath)};base64,{Convert.ToBase64String(bytes)}";
        }

        var html = parsed.ToHtml(image => images.GetValueOrDefault(image));

        return new DocumentationPageContentModel(page.Path, page.Title ?? page.Path, html, parsed.Headings);
    }

    /// <summary>The image's type by its extension, which is all the snapshot keeps of it.</summary>
    /// <remarks>
    /// An SVG is safe as a <c>data:</c> image: a browser runs no script and loads nothing an image names.
    /// </remarks>
    private static string ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".webp" => "image/webp",
        _ => "application/octet-stream"
    };
}
