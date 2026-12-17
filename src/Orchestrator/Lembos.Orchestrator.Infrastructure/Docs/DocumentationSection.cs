namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>
/// One section of a page of the documentation shown now, as search reads it: the text under one heading. A row of the
/// search index, not of the model: it is written whole from the snapshot and read only by search (ADR021).
/// </summary>
/// <remarks>
/// By section rather than by page, so a match names the heading it is under and opens the page there. On Postgres the
/// row keeps where the section is and its words' stems, never its text: the text stays in the encrypted store, which
/// search reads again for the line it shows.
/// </remarks>
internal sealed class DocumentationSection
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public Guid DocumentationId { get; init; }

    /// <summary>The documented entity's type, which search narrows to the types the reader may read.</summary>
    public string SubjectType { get; init; } = null!;

    public Guid SubjectId { get; init; }

    /// <summary>The read whose snapshot this was taken from.</summary>
    public Guid ReadId { get; init; }

    public string Path { get; init; } = null!;

    public string PageTitle { get; init; } = null!;

    /// <summary>The heading the text is under; null for the text before a page's first heading.</summary>
    public string? Heading { get; init; }

    /// <summary>The heading's id in the rendered page, which a match opens the page at.</summary>
    public string? Anchor { get; init; }

    /// <summary>The page's place in the snapshot, which the store keeps its file under.</summary>
    public int PageIndex { get; init; }

    /// <summary>Where the section is in its page, from zero.</summary>
    public int Order { get; init; }

    /// <summary>
    /// The section's words, handed to the database to index and not kept there. On Postgres, a trigger makes the
    /// row's <c>Search</c> column from them and empties this before the row is written, and a check refuses a row that
    /// keeps them. SQLite, which the tests use, has neither, keeps them and matches them as text.
    /// </summary>
    public string? IndexedText { get; init; }

    /// <summary>The language it is indexed in. A row of another language is removed on start and indexed again.</summary>
    public string Language { get; init; } = null!;
}
