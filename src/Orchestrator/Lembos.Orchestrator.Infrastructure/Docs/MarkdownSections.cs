using System.Text;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>A page's text under one heading, as search keeps it.</summary>
/// <param name="Anchor">The heading's id, as the rendered page gives it; null before the first heading.</param>
internal sealed record MarkdownSection(string? Heading, string? Anchor, string Text);

/// <summary>
/// A page's text split at its headings, parsed as the page is rendered, so each section's anchor is the id its heading
/// has on the page.
/// </summary>
internal static class MarkdownSections
{
    /// <summary>How much of one section is kept for search. A section longer than this is searched by its start.</summary>
    internal const int MaxSectionLength = 64 * 1024;

    public static IReadOnlyList<MarkdownSection> Of(string markdown)
    {
        var document = Markdown.Parse(markdown, MarkdownPage.Pipeline);
        List<MarkdownSection> sections = [];

        string? heading = null;
        string? anchor = null;
        var text = new StringBuilder();

        void Close()
        {
            if (heading is not null || text.Length > 0)
                sections.Add(new MarkdownSection(heading, anchor, Cut(text.ToString().Trim())));

            text.Clear();
        }

        foreach (var block in document.Descendants<LeafBlock>())
        {
            switch (block)
            {
                case HeadingBlock headed:
                    Close();
                    heading = TextOf(headed.Inline).Trim();
                    anchor = headed.GetAttributes().Id is { Length: > 0 } id ? MarkdownPage.HeadingPrefix + id : null;
                    break;

                // A diagram's source is not prose a reader searches for.
                case FencedCodeBlock { Info: "mermaid" }:
                    break;

                case CodeBlock code:
                    text.AppendLine(code.Lines.ToString());
                    break;

                default:
                    if (block.Inline is { } inline)
                        text.AppendLine(TextOf(inline));
                    break;
            }
        }

        Close();
        return sections;
    }

    private static string Cut(string text) => text.Length <= MaxSectionLength ? text : text[..MaxSectionLength];

    private static string TextOf(ContainerInline? container)
    {
        if (container is null)
            return string.Empty;

        var text = new StringBuilder();

        foreach (var inline in container.Descendants<Inline>())
        {
            switch (inline)
            {
                case LiteralInline literal:
                    text.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    text.Append(code.Content);
                    break;
                case LineBreakInline:
                    text.Append(' ');
                    break;
            }
        }

        return text.ToString();
    }
}
