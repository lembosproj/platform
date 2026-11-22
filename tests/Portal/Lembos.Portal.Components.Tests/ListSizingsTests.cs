using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

[TestClass]
public class ListSizingsTests
{
    // Why: halves, or the longer list growing to fill, left a short list or an empty state in the middle of the tab
    // and the other pushed to its bottom. Each is as tall as its rows, the second straight under the first, and the
    // space left over goes below the second.
    [TestMethod]
    public void ShortLists_StackFromTheTop_AndLeaveTheRestBelowTheSecond()
    {
        Assert.AreEqual((ListSizing.Content, ListSizing.Fill), ListSizings.Stacked(0, 2));
        Assert.AreEqual((ListSizing.Content, ListSizing.Fill), ListSizings.Stacked(5, 0));
    }

    // Why: a long first list must scroll before it pushes a short second one off the tab, and must not grow past its
    // rows to leave a gap above it.
    [TestMethod]
    public void ALongListAboveAShortOne_ScrollsOnlyIfItMustAndKeepsTheShortOneBeneath()
    {
        Assert.AreEqual((ListSizing.Bounded, ListSizing.Rest), ListSizings.Stacked(12, 1));
    }

    // Why: two long lists each get half and scroll within it, so neither pushes the other off the tab.
    [TestMethod]
    public void TwoLongLists_ShareTheTabEqually()
    {
        Assert.AreEqual((ListSizing.Share, ListSizing.Share), ListSizings.Stacked(9, 14));
    }
}
