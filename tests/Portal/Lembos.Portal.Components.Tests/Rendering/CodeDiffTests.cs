using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// Two versions of a document, with two switches: Compact, only what changed, and Split, the two sides in two columns.
/// </summary>
[TestClass]
public sealed class CodeDiffTests : PortalTestContext
{
    private IRenderedComponent<CodeDiff> Diff() =>
        Render<CodeDiff>(parameters => parameters
            .Add(diff => diff.Before, "a = 1")
            .Add(diff => diff.After, "a = 2")
            .Add(diff => diff.BeforeLabel, "In the state")
            .Add(diff => diff.AfterLabel, "Found"));

    private static string Pressed(IRenderedComponent<CodeDiff> cut, string toggle) =>
        cut.FindAll(".code-diff-toggle").Single(button => button.TextContent == toggle).GetAttribute("aria-pressed")!;

    // Why: in one column the marks say which side each line is from, so the head says which mark is which side; split,
    // each column is one side and its head names that side over it. A head that did not follow the switch would name the
    // wrong side.
    [TestMethod]
    public void ADiff_IsCompactInOneColumnAtFirst_AndItsHeadFollowsSplit()
    {
        // Given
        var cut = Diff();

        // Then
        Assert.AreEqual("− In the state", cut.Find(".code-diff-removed").TextContent.Trim());
        Assert.AreEqual("+ Found", cut.Find(".code-diff-added").TextContent.Trim());
        Assert.AreEqual("true", Pressed(cut, "Compact"));
        Assert.AreEqual("false", Pressed(cut, "Split"));

        // When
        cut.FindAll(".code-diff-toggle").Single(button => button.TextContent == "Split").Click();

        // Then
        Assert.IsEmpty(cut.FindAll(".code-diff-legend"));
        var sides = cut.FindAll(".code-diff-sides span").Select(side => side.TextContent).ToList();
        Assert.AreSequenceEqual(["In the state", "Found"], sides);
        Assert.AreEqual("true", Pressed(cut, "Split"));
        Assert.AreEqual("true", Pressed(cut, "Compact"));
    }

    // Why: Compact and Split say two different things — only what changed, and two columns — so turning one off leaves
    // the other as it was. One switch for both would hide the unchanged lines whenever the sides were in one column.
    [TestMethod]
    public void CompactTurnsOff_OnItsOwn()
    {
        // Given
        var cut = Diff();

        // When
        cut.FindAll(".code-diff-toggle").Single(button => button.TextContent == "Compact").Click();

        // Then
        Assert.AreEqual("false", Pressed(cut, "Compact"));
        Assert.AreEqual("false", Pressed(cut, "Split"));
        Assert.HasCount(1, cut.FindAll(".code-diff-legend"));
    }
}
