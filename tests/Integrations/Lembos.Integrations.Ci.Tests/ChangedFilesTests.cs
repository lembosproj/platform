using System.Diagnostics;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>The files a push changed, compared by Git in a checkout, and every way they can be unknown.</summary>
[TestClass]
public sealed class ChangedFilesTests
{
    private string _checkout = null!;

    [TestInitialize]
    public void Setup()
    {
        _checkout = Directory.CreateTempSubdirectory("lembos-push-").FullName;
        Git("init", "--quiet");
    }

    // Git marks its objects read-only, which Windows refuses to delete.
    [TestCleanup]
    public void Cleanup()
    {
        foreach (var file in Directory.EnumerateFiles(_checkout, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_checkout, recursive: true);
    }

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = _checkout,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in (string[])
                 ["-c", "user.name=Test", "-c", "user.email=test@example.test", "-c", "commit.gpgsign=false", .. arguments])
            start.ArgumentList.Add(argument);

        using var git = Process.Start(start)!;
        var error = git.StandardError.ReadToEndAsync();
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.AreEqual(0, git.ExitCode, error.Result);
        return output.Trim();
    }

    private void Write(string path, string content)
    {
        var file = Path.Combine(_checkout, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private string Commit()
    {
        Git("add", "--all");
        Git("commit", "--quiet", "--no-verify", "-m", "a change");
        return Git("rev-parse", "HEAD");
    }

    private Task<ChangedFiles> OfAsync(string? before, string? after, IReadOnlyList<string>? named = null) =>
        ChangedFiles.OfAsync(
            new DocumentationRefresh("https://github.com/acme/payments", "main", named, before, after),
            _checkout, CancellationToken.None);

    [TestMethod]
    public async Task EveryCommitOfThePush_IsCompared()
    {
        // Given
        Write("docs/run.md", "# Run");
        Write("src/Program.cs", "one");
        var before = Commit();
        Write("docs/run.md", "# Run it");
        Commit();
        Write("docs/new/page.md", "# New");
        var after = Commit();

        // When
        var changed = await OfAsync(before, after);

        // Then
        Assert.IsNull(changed.WhyUnknown);
        Assert.AreSequenceEqual(["docs/new/page.md", "docs/run.md"], changed.Paths, SequenceOrder.InAnyOrder);
    }

    // Why: Git names a moved file only by where it went. The documentation it left would keep showing the page.
    [TestMethod]
    public async Task AMovedPage_NamesTheFolderItLeft()
    {
        // Given
        Write("docs/api/orders.md", "# Orders, with enough text for Git to call it the same file");
        var before = Commit();
        Directory.CreateDirectory(Path.Combine(_checkout, "archive"));
        File.Move(Path.Combine(_checkout, "docs/api/orders.md"), Path.Combine(_checkout, "archive/orders.md"));
        var after = Commit();

        // When
        var changed = await OfAsync(before, after);

        // Then
        Assert.AreSequenceEqual(["archive/orders.md", "docs/api/orders.md"], changed.Paths, SequenceOrder.InAnyOrder);
    }

    // Why: Git writes such a path in quotes with octal escapes, which is under no documentation folder.
    [TestMethod]
    public async Task APathThatIsNotAscii_IsNamedAsItIs()
    {
        // Given
        Write("README.md", "# Payments");
        var before = Commit();
        Write("docs/përdorimi i parë.md", "# First use");
        var after = Commit();

        // When
        var changed = await OfAsync(before, after);

        // Then
        Assert.AreEqual("docs/përdorimi i parë.md", changed.Paths.Single().Normalize());
    }

    // Why: a comparison that fails is ordinary — a first push, a force push, a shallow checkout. Each must leave the
    // files unknown, which reads everything, and never fail the team's pipeline.
    [TestMethod]
    [DataRow(null, "does not say which commit")]
    [DataRow("0000000000000000000000000000000000000000", "nothing was there before")]
    [DataRow("1111111111111111111111111111111111111111", "could not compare")]
    [DataRow("--output=stolen", "are not two commits")]
    public async Task ACommitThatCannotBeCompared_LeavesTheFilesUnknown(string? before, string why)
    {
        // Given
        Write("README.md", "# Payments");
        var after = Commit();

        // When
        var changed = await OfAsync(before, after);

        // Then
        Assert.IsEmpty(changed.Paths);
        StringAssert.Contains(changed.WhyUnknown, why);
    }

    [TestMethod]
    public async Task APushOfAnEmptyCommit_IsKnownToChangeNoFile()
    {
        // Given
        Write("README.md", "# Payments");
        var before = Commit();
        Git("commit", "--quiet", "--no-verify", "--allow-empty", "-m", "nothing");
        var after = Git("rev-parse", "HEAD");

        // When
        var changed = await OfAsync(before, after);

        // Then
        Assert.IsEmpty(changed.Paths);
        Assert.IsNull(changed.WhyUnknown);
    }

    [TestMethod]
    public async Task AFolderThatIsNoCheckout_LeavesTheFilesUnknown()
    {
        // Given
        var elsewhere = Directory.CreateTempSubdirectory("lembos-no-checkout-").FullName;

        try
        {
            // When
            var changed = await ChangedFiles.OfAsync(
                new DocumentationRefresh("https://github.com/acme/payments", "main", null, new string('a', 40), new string('b', 40)),
                elsewhere, CancellationToken.None);

            // Then
            Assert.IsEmpty(changed.Paths);
            StringAssert.Contains(changed.WhyUnknown, "could not compare");
        }
        finally
        {
            Directory.Delete(elsewhere);
        }
    }

    [TestMethod]
    public async Task FilesThePipelineNames_AreTaken_WithNothingCompared()
    {
        // When
        var changed = await OfAsync(null, null, ["docs/run.md"]);

        // Then
        Assert.IsNull(changed.WhyUnknown);
        Assert.AreSequenceEqual(["docs/run.md"], changed.Paths);
    }

    [TestMethod]
    public async Task MoreFilesThanAreNamed_AreUnknown()
    {
        // When
        var changed = await OfAsync(null, null, [.. Enumerable.Range(0, ChangedFiles.MaxFiles + 1).Select(file => $"{file}.md")]);

        // Then
        Assert.IsEmpty(changed.Paths);
        StringAssert.Contains(changed.WhyUnknown, "more than");
    }
}
