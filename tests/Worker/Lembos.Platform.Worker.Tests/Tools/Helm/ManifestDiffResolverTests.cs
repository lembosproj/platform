using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>
/// What a reader is asked to approve.
/// </summary>
/// <remarks>
/// Helm has no plan, so this is the whole of "what would be different" — and it is the artifact a person
/// agrees to before anything reaches production. A diff that reports noise is worse than none: a reader
/// who sees churn on a rollout that changes nothing stops reading it.
/// </remarks>
[TestClass]
public class ManifestDiffResolverTests
{
    // Why: the case that would make the diff useless. Helm's `get manifest` and `template` disagree about
    // document separators and trailing whitespace, so a comparison that kept them would report a change
    // on every rollout that changed nothing.
    [TestMethod]
    public void AManifestThatDiffersOnlyInSeparatorsAndWhitespace_ReadsAsNoChange()
    {
        var installed = "---\napiVersion: v1\nkind: Service   \n\n---\nmetadata:\n  name: checkout\n";
        var rendered = "apiVersion: v1\nkind: Service\nmetadata:\n  name: checkout";

        var diff = ManifestDiffResolver.Between(installed, rendered);

        Assert.IsFalse(diff.HasChanges, diff.Transcript);
        Assert.Contains("No changes", diff.Transcript);
    }

    // Why: a first install has no left side, and saying "everything is new" is true rather than alarming.
    [TestMethod]
    public void AFirstInstall_ReadsAsEverythingBeingNew()
    {
        var diff = ManifestDiffResolver.Between(string.Empty, "kind: Deployment\nmetadata:\n  name: checkout");

        Assert.IsTrue(diff.HasChanges);
        Assert.Contains("First install", diff.Transcript);
    }

    // Why: the ordinary case, and the one a reader acts on — an image tag moving.
    [TestMethod]
    public void AChangedValue_ShowsBothSides()
    {
        var diff = ManifestDiffResolver.Between(
            "kind: Deployment\nimage: checkout:1.4.1",
            "kind: Deployment\nimage: checkout:1.4.2");

        Assert.IsTrue(diff.HasChanges);
        Assert.Contains("+ image: checkout:1.4.2", diff.Transcript);
        Assert.Contains("- image: checkout:1.4.1", diff.Transcript);
        Assert.DoesNotContain("+ kind: Deployment", diff.Transcript, "An unchanged line was reported.");
    }

    // Why: a chart that adds a CRD renders thousands of lines and a reader scrolls past them. The count
    // is what they act on, so it has to survive the truncation.
    [TestMethod]
    public void AVeryLargeDifference_IsTruncated_ButStillCounted()
    {
        var rendered = string.Join('\n', Enumerable.Range(0, 2_000).Select(i => $"  key{i}: value"));

        var diff = ManifestDiffResolver.Between(string.Empty, rendered);

        Assert.IsTrue(diff.HasChanges);
        Assert.Contains("2000 line(s) of manifest", diff.Transcript);
        Assert.IsLessThan(
            rendered.Length, diff.Transcript.Length, "The whole manifest was printed rather than a summary.");
    }

    // Why: a chart that renders nothing against a release that holds nothing is not a change, and saying
    // so plainly beats an empty diff that reads as a failure to produce one.
    [TestMethod]
    public void NothingOnEitherSide_SaysSo()
    {
        var diff = ManifestDiffResolver.Between(string.Empty, "   \n---\n");

        Assert.IsFalse(diff.HasChanges);
        Assert.Contains("renders nothing", diff.Transcript);
    }
}
