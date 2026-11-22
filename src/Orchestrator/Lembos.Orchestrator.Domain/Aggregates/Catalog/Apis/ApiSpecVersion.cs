using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;

/// <summary>
/// One version of an Api's specification, held inline (<see cref="Content"/>) or by reference (<see cref="Url"/>).
/// <see cref="VersionEntity.EnsureContentMutable"/> freezes the content at publish.
/// </summary>
public class ApiSpecVersion : VersionEntity
{
    public string? Content { get; private set; }

    /// <summary>MIME type of <see cref="Content"/>, e.g. "application/yaml".</summary>
    public string? ContentType { get; private set; }

    public string? Url { get; private set; }

    // EF Core
    protected ApiSpecVersion() { }

    public ApiSpecVersion(
        Guid apiId,
        string versionTag,
        string? content,
        string? contentType,
        string? url,
        string? description,
        Guid? createdById)
        : base(apiId, versionTag, ContentHashFor(content, url), description, createdById)
    {
        RequireContentOrUrl(content, url);

        Content = content;
        ContentType = contentType;
        Url = url;
    }

    /// <summary>A draft with no document yet. Publishing refuses it until it has one.</summary>
    internal ApiSpecVersion(Guid apiId, string versionTag, string? description, Guid? createdById)
        : base(apiId, versionTag, ContentHashFor(null, null), description, createdById)
    {
    }

    public bool HasDocument => !string.IsNullOrWhiteSpace(Content) || !string.IsNullOrWhiteSpace(Url);

    /// <summary>Takes another version's document as this draft's starting point — never its tag or notes.</summary>
    internal void CopyContentFrom(ApiSpecVersion seed)
    {
        EnsureContentMutable();

        Content = seed.Content;
        ContentType = seed.ContentType;
        Url = seed.Url;
        SetContentHash(ContentHashFor(Content, Url));
    }

    public void UpdateContent(string? content, string? contentType, string? url)
    {
        EnsureContentMutable();
        RequireContentOrUrl(content, url);

        Content = content;
        ContentType = contentType;
        Url = url;
        SetContentHash(ContentHashFor(content, url));
    }

    private static void RequireContentOrUrl(string? content, string? url)
    {
        if (string.IsNullOrWhiteSpace(content) && string.IsNullOrWhiteSpace(url))
            throw new OrchestratorDomainException(
                "Either specification content or a specification URL is required.");
    }

    private static string ContentHashFor(string? content, string? url)
    {
        var payload = content ?? url ?? string.Empty;
        return $"sha256:{Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)))}";
    }
}
