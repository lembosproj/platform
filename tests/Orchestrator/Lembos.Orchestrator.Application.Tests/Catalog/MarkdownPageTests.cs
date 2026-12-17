using Lembos.Orchestrator.Infrastructure.Docs;

namespace Lembos.Orchestrator.Application.Tests.Catalog;

/// <summary>
/// Documentation from a team's repository can never run code in a reader's browser or make it call another host: what
/// HTML a page becomes is decided when it is rendered.
/// </summary>
[TestClass]
public class MarkdownPageTests
{
    private static readonly string[] Pages = ["README.md", "guides/run.md", "guides/deep/more.md"];
    private static readonly string[] Images = ["images/flow.png", "guides/shot.svg"];

    private static string Render(string markdown, string pagePath = "README.md", string folder = "docs") =>
        MarkdownPage.Parse(markdown, pagePath, folder, Pages.Contains, Images.Contains, "?tab=docs&page={path}")
            .ToHtml(path => $"data:image/png;base64,{path.Length}");

    // Why: HTML a page writes is markup the page's author chose, scripts and event handlers among it.
    [TestMethod]
    [DataRow("<script>alert(1)</script>")]
    [DataRow("<img src=x onerror=alert(1)>")]
    [DataRow("Text <b onclick=\"alert(1)\">bold</b>")]
    [DataRow("<style>body{display:none}</style>")]
    public void RawHtml_IsShownAsText(string markdown)
    {
        // Given / When
        var html = Render(markdown);

        // Then
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<b ", html);
        Assert.DoesNotContain("<style", html);
        StringAssert.Contains(html, "&lt;");
    }

    [TestMethod]
    [DataRow("[click](javascript:alert(1))")]
    [DataRow("[click](data:text/html,<script>alert(1)</script>)")]
    [DataRow("[click](vbscript:msgbox)")]
    [DataRow("[click](http://example.com)")]
    [DataRow("[click](//evil.example/x)")]
    public void ALinkToAnythingButHttpsMailtoOrTheFolder_IsItsText(string markdown)
    {
        // Given / When
        var html = Render(markdown);

        // Then
        Assert.DoesNotContain("<a", html);
        StringAssert.Contains(html, "click");
    }

    // Why: a table wider than the page would widen the page's whole column, and the text around it would scroll
    // sideways with it; in its own box it scrolls alone.
    [TestMethod]
    public void ATable_IsInABoxOfItsOwn()
    {
        // Given / When
        var html = Render("| Setting | Default |\n|---|---|\n| `maxPages` | 500 |");

        // Then
        StringAssert.Contains(html, "<div class=\"documentation-table\">\n<table>");
        StringAssert.Contains(html, "</table>\n</div>");
    }

    [TestMethod]
    public void AnHttpsLink_OpensInANewTab_AndSaysItLeavesLembos()
    {
        // Given / When
        var html = Render("[the runbook](https://wiki.example.com/runbook)");

        // Then
        StringAssert.Contains(html, "href=\"https://wiki.example.com/runbook\"");
        StringAssert.Contains(html, "target=\"_blank\"");
        StringAssert.Contains(html, "rel=\"noopener noreferrer\"");
        StringAssert.Contains(html, "Opens outside Lembos");
    }

    [TestMethod]
    public void AMailtoLink_StaysALink()
    {
        // Given / When
        var html = Render("[write](mailto:team@example.com)");

        // Then
        StringAssert.Contains(html, "href=\"mailto:team@example.com\"");
    }

    [TestMethod]
    [DataRow("README.md", "[run](guides/run.md)", "guides%2Frun.md")]
    [DataRow("guides/run.md", "[more](./deep/more.md#why)", "guides%2Fdeep%2Fmore.md#doc-why")]
    [DataRow("guides/deep/more.md", "[home](../../README.md)", "README.md")]
    [DataRow("guides/run.md", "[home](/docs/README.md)", "README.md")]
    public void ALinkToAnotherPage_OpensItInTheTab(string from, string markdown, string target)
    {
        // Given / When
        var html = Render(markdown, from);

        // Then
        StringAssert.Contains(html, $"href=\"?tab=docs&amp;page={target}\"");
    }

    [TestMethod]
    [DataRow("[out](../../secrets.md)")]
    [DataRow("[elsewhere](/src/Program.cs)")]
    [DataRow("[missing](nope.md)")]
    public void ALinkOutOfTheFolder_OrToNoPage_IsItsText(string markdown)
    {
        // Given / When
        var html = Render(markdown);

        // Then
        Assert.DoesNotContain("<a", html);
    }

    [TestMethod]
    public void AnAnchor_StaysALink_AndHeadingsHaveIds()
    {
        // Given
        var page = MarkdownPage.Parse(
            "# Running it\n\nSee [start](#start-it).\n\n## Start it\n", "README.md", "docs", Pages.Contains, Images.Contains, null);

        // When
        var html = page.ToHtml(_ => null);

        // Then
        StringAssert.Contains(html, "href=\"./README.md#doc-start-it\"");
        StringAssert.Contains(html, "id=\"doc-start-it\"");
        Assert.HasCount(2, page.Headings);
        Assert.AreEqual("Start it", page.Headings[1].Text);
    }

    // Why: an image from another host is a request from the reader's browser that the page's author chose.
    [TestMethod]
    [DataRow("![tracker](https://evil.example/pixel.png)")]
    [DataRow("![secret](../../private.png)")]
    [DataRow("![missing](images/none.png)")]
    public void AnImageNotInTheSnapshot_IsItsDescription(string markdown)
    {
        // Given / When
        var html = Render(markdown);

        // Then
        Assert.DoesNotContain("<img", html);
        StringAssert.Contains(html, markdown[2..markdown.IndexOf(']')]);
    }

    [TestMethod]
    public void AnImageInTheSnapshot_IsShownFromIt()
    {
        // Given / When
        var html = Render("![flow](../images/flow.png)", "guides/run.md");

        // Then
        StringAssert.Contains(html, "<img src=\"data:image/png;base64,");
    }

    // Why: GitHub's alerts are how a runbook says "do not skip this"; shown as a quote with [!WARNING] in it, the warning
    // reads as noise. The kind is one of GitHub's five, so a page cannot name a class of its own through it.
    [TestMethod]
    [DataRow("NOTE", "note")]
    [DataRow("WARNING", "warning")]
    [DataRow("CAUTION", "caution")]
    public void AnAlert_IsABoxOfItsKind(string written, string kind)
    {
        // Given / When
        var html = Render($"> [!{written}]\n> Rotate the key first.\n");

        // Then
        StringAssert.Contains(html, $"markdown-alert-{kind}");
        StringAssert.Contains(html, "Rotate the key first.");
        Assert.DoesNotContain($"[!{written}]", html);
    }

    // Why: Markdig takes any word as an alert's kind and writes it into a class. Only letters get through, behind the
    // markdown-alert- prefix, so a page can name no attribute and no class of the Portal's own.
    [TestMethod]
    public void AnAlertOfAnotherKind_IsANeutralBox_AndAKindThatIsNoWord_StaysAQuote()
    {
        // Given / When
        var other = Render("> [!ONCLICK]\n> text\n");
        var injected = Render("> [!x\" onclick=\"y]\n> text\n");

        // Then
        StringAssert.Contains(other, "class=\"markdown-alert markdown-alert-onclick\"");
        Assert.DoesNotContain("onclick=\"", injected);
        StringAssert.Contains(injected, "<blockquote>");
    }

    // Why: front matter is a site generator's settings, not text; rendered, it opens every ADR with a rule and its id.
    [TestMethod]
    public void FrontMatter_IsLeftOutOfThePage()
    {
        // Given / When
        var html = Render("---\nid: adr-018\ntitle: \"ADR018\"\n---\n\n## Context\n");

        // Then
        Assert.DoesNotContain("adr-018", html);
        Assert.DoesNotContain("<hr", html);
        StringAssert.Contains(html, "Context");
    }

    // Why: a template naming another host would turn every link between pages into a link away from Lembos.
    [TestMethod]
    public void APageHrefOnAnotherHost_IsNotUsed()
    {
        // Given / When
        var html = MarkdownPage.Parse("[run](guides/run.md)", "README.md", "docs", Pages.Contains, Images.Contains,
                "https://evil.example/?p={path}")
            .ToHtml(_ => null);

        // Then
        StringAssert.Contains(html, "href=\"./guides/run.md\"");
    }

    // Why: Git allows a colon in a file name, and a page named javascript:x.md linked by its bare path is a link a browser
    // runs.
    [TestMethod]
    public void APageNamedLikeAScheme_IsLinkedSoNoBrowserRunsIt()
    {
        // Given
        string[] pages = ["README.md", "javascript:alert(1).md"];

        // When
        var html = MarkdownPage.Parse("[x](./javascript:alert(1).md)", "README.md", "", pages.Contains, _ => false, null)
            .ToHtml(_ => null);

        // Then
        Assert.DoesNotContain("href=\"javascript:", html);
        StringAssert.Contains(html, "href=\"./javascript%3Aalert%281%29.md\"");
    }
}
