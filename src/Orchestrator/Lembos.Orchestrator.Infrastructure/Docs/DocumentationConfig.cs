using Lembos.Core.Configuration;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>How much of a documentation folder a read takes (ADR021).</summary>
/// <remarks>
/// The contract's <c>documentation</c> section. Its defaults are the domain's, so a host started without the contract
/// reads up to the same limits.
/// </remarks>
public sealed class DocumentationConfig : IValidatableConfig
{
    public const string SectionName = "Documentation";

    private const long Megabyte = 1024 * 1024;

    public int MaxPages { get; set; } = DocumentationLimits.Default.MaxPages;

    public int MaxPageMegabytes { get; set; } = (int)(DocumentationLimits.Default.MaxPageBytes / Megabyte);

    public int MaxImageMegabytes { get; set; } = (int)(DocumentationLimits.Default.MaxImageBytes / Megabyte);

    public int MaxFolderMegabytes { get; set; } = (int)(DocumentationLimits.Default.MaxSnapshotBytes / Megabyte);

    /// <summary>The language the documentation is searched in, a Postgres text search configuration.</summary>
    public string SearchLanguage { get; set; } = DocumentationSearchLanguage.Default.Name;

    public DocumentationLimits ToLimits() =>
        new(MaxPages, MaxPageMegabytes * Megabyte, MaxImageMegabytes * Megabyte, MaxFolderMegabytes * Megabyte);

    public IEnumerable<string> Validate()
    {
        // A limit of zero would refuse every folder, and read as documentation that is broken rather than turned off.
        foreach (var (key, value) in new[]
                 {
                     (nameof(MaxPages), MaxPages),
                     (nameof(MaxPageMegabytes), MaxPageMegabytes),
                     (nameof(MaxImageMegabytes), MaxImageMegabytes),
                     (nameof(MaxFolderMegabytes), MaxFolderMegabytes)
                 })
        {
            if (value < 1)
                yield return $"{SectionName}:{key} is {value}. It must be 1 or more.";
        }

        if (!DocumentationSearchLanguage.Known.Contains(SearchLanguage?.Trim().ToLowerInvariant() ?? string.Empty))
        {
            yield return $"{SectionName}:{nameof(SearchLanguage)} is '{SearchLanguage}'. It must be one of: "
                         + $"{string.Join(", ", DocumentationSearchLanguage.Known)}.";
        }
    }
}
