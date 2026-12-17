using Lembos.Platform.Worker.Workflows.Documentation;

namespace Lembos.Platform.Worker.Tests.Workflows.Documentation;

/// <summary>
/// A read takes the folder's pages and images and nothing else of the repository, within the limits, and never
/// follows a link out of the checkout.
/// </summary>
[TestClass]
public class DocumentationFolderTests
{
    private static readonly DocumentationReadLimits Limits = new(500, 2 * 1024 * 1024, 5 * 1024 * 1024, 50 * 1024 * 1024);

    private string _root = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "lembos-docs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string content)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [TestMethod]
    public void Read_TakesPagesAndImages_NumberedByPath_AndLeavesTheRest()
    {
        // Given
        Write("README.md", "# Payments\n");
        Write("guides/run.md", "Intro\n\n## Running it\n");
        Write("images/flow.png", "png");
        Write("src/Program.cs", "code");
        Write(".git/HEAD", "ref");

        // When
        var (files, refused) = DocumentationFolder.Read(_root, "docs", Limits);

        // Then
        Assert.IsNull(refused);
        CollectionAssert.AreEqual(
            new[] { "README.md", "guides/run.md", "images/flow.png" }, files.Select(file => file.Path).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, files.Select(file => file.Index).ToArray());
        Assert.AreEqual("Payments", files[0].Title);
        Assert.AreEqual("Running it", files[1].Title);
        Assert.IsNull(files[2].Title);
    }

    // Why: a link checked out of a repository can point anywhere on the worker, its own secrets included.
    [TestMethod]
    public void Read_NeverFollowsALink()
    {
        // Given
        Write("README.md", "# Payments\n");
        var outside = Path.Combine(Path.GetTempPath(), "lembos-docs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.md"), "# Secret");

        try
        {
            File.CreateSymbolicLink(Path.Combine(_root, "linked.md"), Path.Combine(outside, "secret.md"));
            Directory.CreateSymbolicLink(Path.Combine(_root, "folder"), outside);

            // When
            var (files, _) = DocumentationFolder.Read(_root, "docs", Limits);

            // Then
            CollectionAssert.AreEqual(new[] { "README.md" }, files.Select(file => file.Path).ToArray());
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [TestMethod]
    public void Read_AFolderOverALimit_IsNotRead_AndNamesTheLimit()
    {
        // Given
        Write("a.md", "# A");
        Write("b.md", "# B");

        // When
        var (files, refused) = DocumentationFolder.Read(_root, "docs", Limits with { MaxPages = 1 });

        // Then
        Assert.IsEmpty(files);
        StringAssert.Contains(refused, "at most 1 are read");
    }

    [TestMethod]
    public void Read_AFolderThatIsNotThere_SaysSo()
    {
        // Given / When
        var (_, refused) = DocumentationFolder.Read(Path.Combine(_root, "none"), "docs", Limits);

        // Then
        StringAssert.Contains(refused, "'docs' is not a folder");
    }

    [TestMethod]
    public void Read_AFolderWithNoPage_SaysSo()
    {
        // Given
        Write("logo.png", "png");

        // When
        var (_, refused) = DocumentationFolder.Read(_root, "", Limits);

        // Then
        StringAssert.Contains(refused, "has no Markdown page");
    }

    [TestMethod]
    [DataRow("---\ntitle: \"ADR018: Source Access\"\n---\n## Context\n", "ADR018: Source Access")]
    [DataRow("---\nid: adr-018\n---\n# Real title\n", "Real title")]
    [DataRow("```\n# not a heading\n```\n\nSetext\n======\n", "Setext")]
    [DataRow("No heading here.\n", "page")]
    [DataRow("## Closed ##\n", "Closed")]
    public void TitleOf_IsTheFirstHeading_OrTheFileName(string content, string title)
    {
        // Given
        Write("page.md", content);

        // When / Then
        Assert.AreEqual(title, DocumentationFolder.TitleOf(Path.Combine(_root, "page.md")));
    }

    [TestMethod]
    public void Batches_KeepEachUnderItsSize_AndAFileLargerThanOneAlone()
    {
        // Given
        var size = DocumentationActivities.BatchBytes;
        DocumentationFileFound[] files =
        [
            new(0, "a.md", "", "A", size / 2),
            new(1, "b.md", "", "B", size / 2),
            new(2, "big.png", "", null, size * 2),
            new(3, "c.md", "", "C", 10)
        ];

        // When
        var batches = DocumentationActivities.Batches(files).Select(batch => batch.Select(file => file.Index).ToArray()).ToList();

        // Then
        Assert.HasCount(3, batches);
        CollectionAssert.AreEqual(new[] { 0, 1 }, batches[0]);
        CollectionAssert.AreEqual(new[] { 2 }, batches[1]);
        CollectionAssert.AreEqual(new[] { 3 }, batches[2]);
    }
}
