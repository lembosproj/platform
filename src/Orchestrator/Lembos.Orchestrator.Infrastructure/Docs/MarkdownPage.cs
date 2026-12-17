using System.Text;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Extensions.Tables;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>
/// One page of a team's Markdown, parsed and made safe to render: what HTML it may become is decided here, before any
/// browser sees it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Nothing the page writes reaches the HTML as markup.</b> Raw HTML is not parsed, so it is shown as text, and no
/// extension that lets the page set attributes is used. What remains is the HTML Markdig writes for Markdown, whose
/// text and URLs it escapes.
/// </para>
/// <para>
/// <b>Every URL is decided here.</b> A link stays a link only to <c>https:</c>, to <c>mailto:</c>, to a heading of the
/// page, or to another page of the folder, which opens in the Docs tab. A link to anything else is shown as its text.
/// An image is shown only from the snapshot, as a <c>data:</c> address, so a page cannot make a reader's browser call
/// another host. Any other image is shown as its description.
/// </para>
/// </remarks>
internal sealed class MarkdownPage
{
    /// <summary>
    /// The Markdown Lembos renders: CommonMark with tables, task lists, strikethrough, heading ids and GitHub's alerts
    /// (<c>&gt; [!NOTE]</c>), which become a box of a fixed kind the page cannot add attributes to. Front matter is read
    /// as front matter, and left out of the page, as a site generator leaves it. Not
    /// <c>UseAdvancedExtensions</c>, whose generic attributes would let a page write any attribute, an event handler
    /// among them.
    /// </summary>
    internal static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UseYamlFrontMatter()
        .UseAlertBlocks()
        .UsePipeTables()
        .UseEmphasisExtras()
        .UseTaskLists()
        .UseAutoLinks()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .Build();

    private const string LeavesLembos = "Opens outside Lembos";

    /// <summary>What every heading's id starts with.</summary>
    internal const string HeadingPrefix = "doc-";

    private readonly MarkdownDocument _document;
    private readonly List<(LinkInline Image, string Path)> _images = [];

    private MarkdownPage(MarkdownDocument document) => _document = document;

    /// <summary>The paths of the snapshot's images the page shows, which its HTML needs the bytes of.</summary>
    public IEnumerable<string> ImagePaths => _images.Select(image => image.Path).Distinct(StringComparer.Ordinal);

    /// <param name="pagePath">The page's own path in the folder, which its relative links start from.</param>
    /// <param name="folder">The documentation's folder in the repository, which a link from the root may name.</param>
    /// <param name="isPage">Whether a path in the folder is a page of the snapshot.</param>
    /// <param name="isImage">Whether a path in the folder is an image of the snapshot.</param>
    /// <param name="pageHref">What a link to another page points to, with <c>{path}</c> for its path.</param>
    public static MarkdownPage Parse(
        string markdown,
        string pagePath,
        string folder,
        Func<string, bool> isPage,
        Func<string, bool> isImage,
        string? pageHref)
    {
        var page = new MarkdownPage(Markdown.Parse(markdown, Pipeline));
        var directory = pagePath.Contains('/') ? pagePath[..pagePath.LastIndexOf('/')] : string.Empty;

        // Every id the page's headings get is prefixed, so a heading cannot take an id the reader's page already uses.
        foreach (var heading in page._document.Descendants<HeadingBlock>())
        {
            if (heading.GetAttributes().Id is { Length: > 0 } id)
                heading.GetAttributes().Id = HeadingPrefix + id;
        }

        foreach (var link in page._document.Descendants<LinkInline>().ToList())
        {
            if (link.IsImage)
            {
                if (InFolder(link.Url, directory, folder) is var (path, _) && isImage(path))
                    page._images.Add((link, path));
                else
                    link.ReplaceBy(new LiteralInline(TextOf(link)));

                continue;
            }

            switch (Classify(link.Url, pagePath, directory, folder, isPage, pageHref))
            {
                case (LinkKind.External, _):
                    MarkExternal(link);
                    break;
                case (LinkKind.Page, var href):
                    link.Url = href;
                    break;
                case (LinkKind.Anchor, var href):
                    link.Url = href;
                    break;
                default:
                    Unwrap(link);
                    break;
            }
        }

        foreach (var autolink in page._document.Descendants<AutolinkInline>().ToList())
        {
            if (autolink.IsEmail || IsExternal(autolink.Url))
            {
                autolink.GetAttributes().AddPropertyIfNotExist("target", "_blank");
                autolink.GetAttributes().AddPropertyIfNotExist("rel", "noopener noreferrer");
                autolink.GetAttributes().AddPropertyIfNotExist("title", LeavesLembos);
            }
            else
            {
                autolink.ReplaceBy(new LiteralInline(autolink.Url));
            }
        }

        return page;
    }

    /// <summary>The page's headings, for its outline, with the ids its HTML gives them.</summary>
    public IReadOnlyList<DocumentationHeadingModel> Headings =>
    [
        .. _document.Descendants<HeadingBlock>()
            .Where(heading => heading.GetAttributes().Id is { Length: > 0 })
            .Select(heading => new DocumentationHeadingModel(
                heading.Level, heading.GetAttributes().Id!, TextOf(heading.Inline)))
    ];

    /// <summary>The page as HTML, with each image the snapshot holds as a <c>data:</c> address.</summary>
    /// <param name="imageData">The <c>data:</c> address of an image's bytes; null where they are not kept.</param>
    public string ToHtml(Func<string, string?> imageData)
    {
        foreach (var (image, path) in _images)
        {
            if (imageData(path) is { } data)
            {
                image.Url = data;
                image.GetAttributes().AddPropertyIfNotExist("loading", "lazy");
            }
            else
            {
                image.ReplaceBy(new LiteralInline(TextOf(image)));
            }
        }

        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);

        if (renderer.ObjectRenderers.Find<HtmlTableRenderer>() is { } tables)
            renderer.ObjectRenderers.Replace<HtmlTableRenderer>(new ScrollingTableRenderer(tables));

        renderer.Render(_document);
        writer.Flush();
        return writer.ToString();
    }

    /// <summary>
    /// A table inside a box of its own, which scrolls sideways when the table is wider than the page: the page's column
    /// keeps its width, and the text around the table does not move.
    /// </summary>
    private sealed class ScrollingTableRenderer(HtmlTableRenderer table) : HtmlObjectRenderer<Table>
    {
        protected override void Write(HtmlRenderer renderer, Table obj)
        {
            renderer.EnsureLine();
            renderer.Write("<div class=\"documentation-table\">");
            ((IMarkdownObjectRenderer)table).Write(renderer, obj);
            renderer.Write("</div>");
            renderer.EnsureLine();
        }
    }

    // ── Links ──

    private enum LinkKind
    {
        None,
        External,
        Anchor,
        Page
    }

    private static (LinkKind Kind, string? Href) Classify(
        string? url,
        string pagePath,
        string directory,
        string folder,
        Func<string, bool> isPage,
        string? pageHref)
    {
        if (string.IsNullOrWhiteSpace(url))
            return (LinkKind.None, null);

        if (IsExternal(url) || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return (LinkKind.External, null);

        // A heading of this page, through the page's own address: a bare fragment resolves against the reader's base
        // address, which need not be this page.
        if (url.StartsWith('#'))
            return (LinkKind.Anchor, PageHref(pagePath, pageHref) + Anchor(url));

        if (InFolder(url, directory, folder) is var (path, fragment) && isPage(path))
            return (LinkKind.Page, PageHref(path, pageHref) + Anchor(fragment));

        return (LinkKind.None, null);
    }

    private static bool IsExternal(string? url) =>
        url is not null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where a relative URL leads inside the folder, and its fragment. Null for a URL with a scheme, or one that leaves
    /// the folder. A URL from the repository's root, <c>/docs/run.md</c>, is in the folder when it starts with it.
    /// </summary>
    private static (string Path, string Fragment)? InFolder(string? url, string directory, string folder)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith("//", StringComparison.Ordinal) || HasScheme(url))
            return null;

        var hash = url.IndexOf('#');
        var fragment = hash >= 0 ? url[hash..] : string.Empty;
        var target = hash >= 0 ? url[..hash] : url;

        var query = target.IndexOf('?');
        if (query >= 0)
            target = target[..query];

        target = Uri.UnescapeDataString(target).Replace('\\', '/');

        if (target.Length == 0)
            return null;

        string start;

        if (target.StartsWith('/'))
        {
            var fromRoot = target.TrimStart('/');

            if (folder.Length == 0)
            {
                target = fromRoot;
            }
            else if (fromRoot.StartsWith(folder + "/", StringComparison.Ordinal))
            {
                target = fromRoot[(folder.Length + 1)..];
            }
            else
            {
                return null;
            }

            start = string.Empty;
        }
        else
        {
            start = directory;
        }

        var segments = new List<string>(start.Length == 0 ? [] : start.Split('/'));

        foreach (var segment in target.Split('/'))
        {
            switch (segment)
            {
                case "" or ".":
                    continue;
                case "..":
                    if (segments.Count == 0)
                        return null;

                    segments.RemoveAt(segments.Count - 1);
                    continue;
                default:
                    segments.Add(segment);
                    continue;
            }
        }

        return segments.Count == 0 ? null : (string.Join('/', segments), fragment);
    }

    private static bool HasScheme(string url)
    {
        var colon = url.IndexOf(':');
        var slash = url.IndexOf('/');
        return colon > 0 && (slash < 0 || colon < slash);
    }

    /// <summary>
    /// A link to another page: the template the reader gave, where it is a path or a query on the same site, or else
    /// the page's own path. A template naming another host is not used, so a caller cannot make a page link elsewhere.
    /// </summary>
    /// <remarks>
    /// The page's own path is written relative, starting <c>./</c>, and each part escaped. A file Git allows to be named
    /// <c>javascript:x.md</c> would otherwise be a link a browser runs.
    /// </remarks>
    private static string PageHref(string path, string? pageHref) =>
        pageHref is { } template
        && template.Contains("{path}", StringComparison.Ordinal)
        && (template.StartsWith('?') || (template.StartsWith('/') && !template.StartsWith("//", StringComparison.Ordinal)))
            ? template.Replace("{path}", Uri.EscapeDataString(path), StringComparison.Ordinal)
            : "./" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>A fragment naming a heading, as the heading's prefixed id; empty for none.</summary>
    private static string Anchor(string fragment) =>
        fragment.Length > 1 ? $"#{HeadingPrefix}{Uri.EscapeDataString(Uri.UnescapeDataString(fragment[1..]))}" : string.Empty;

    private static void MarkExternal(LinkInline link)
    {
        var attributes = link.GetAttributes();
        attributes.AddPropertyIfNotExist("target", "_blank");
        attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");

        if (string.IsNullOrEmpty(link.Title))
            link.Title = LeavesLembos;
    }

    /// <summary>Puts a link's text where the link was, so it reads as the words it wrapped.</summary>
    private static void Unwrap(LinkInline link)
    {
        var child = link.FirstChild;

        while (child is not null)
        {
            var next = child.NextSibling;
            child.Remove();
            link.InsertBefore(child);
            child = next;
        }

        link.Remove();
    }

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
            }
        }

        return text.ToString();
    }
}
