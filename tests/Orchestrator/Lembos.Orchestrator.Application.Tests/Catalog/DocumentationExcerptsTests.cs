using Lembos.Orchestrator.Infrastructure.Docs;

namespace Lembos.Orchestrator.Application.Tests.Catalog;

/// <summary>A search match is shown as the line its words are in, cut around them, with the words marked.</summary>
[TestClass]
public class DocumentationExcerptsTests
{
    [TestMethod]
    public void TermsOf_LeavesOutTheWordsToExclude_AndThePhrasesQuotes()
    {
        // Given / When
        var terms = DocumentationExcerpts.TermsOf("\"rotate key\" -draft or helm");

        // Then
        CollectionAssert.AreEqual(new[] { "rotate", "key", "helm" }, terms.ToArray());
    }

    [TestMethod]
    public void Of_ALongLine_IsCutAroundTheFirstWord()
    {
        // Given
        var line = new string('a', 400) + " rotate the key " + new string('b', 400);

        // When
        var (excerpt, marks) = DocumentationExcerpts.Of(line, ["rotate"]);

        // Then
        Assert.IsLessThanOrEqualTo(DocumentationExcerpts.MaxLength + 2, excerpt.Length);
        Assert.StartsWith("…", excerpt);
        Assert.EndsWith("…", excerpt);
        Assert.AreEqual("rotate", excerpt.Substring(marks.Single().Start, marks.Single().Length));
    }

    // Why: a word matched by its stem in Postgres is not in the line as typed; the section still says where it is.
    [TestMethod]
    public void Of_AWordFoundOnlyByItsStem_ShowsTheSectionsFirstLine_Unmarked()
    {
        // Given / When
        var (excerpt, marks) = DocumentationExcerpts.Of("Deployments run nightly.\nOther text.", ["deploying"]);

        // Then
        Assert.AreEqual("Deployments run nightly.", excerpt);
        Assert.IsEmpty(marks);
    }

    [TestMethod]
    public void Of_OverlappingWords_AreMarkedOnce()
    {
        // Given / When
        var (_, marks) = DocumentationExcerpts.Of("keyring", ["key", "keyring"]);

        // Then
        Assert.HasCount(1, marks);
        Assert.AreEqual(7, marks[0].Length);
    }

    [TestMethod]
    public void Sections_SplitAtHeadings_WithTheAnchorsThePageHas()
    {
        // Given / When
        var sections = MarkdownSections.Of("Intro text.\n\n# Title\n\nBody.\n\n## Run it\n\n```bash\nkubectl get pods\n```\n");

        // Then
        Assert.HasCount(3, sections);
        Assert.IsNull(sections[0].Heading);
        Assert.AreEqual("doc-run-it", sections[2].Anchor);
        StringAssert.Contains(sections[2].Text, "kubectl get pods");
    }
}
