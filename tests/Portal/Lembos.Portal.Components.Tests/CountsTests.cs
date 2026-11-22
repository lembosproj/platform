using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>A count as a heading or a chip shows it.</summary>
[TestClass]
public class CountsTests
{
    // Why: a chip or a tab title has room for two digits; past them the count reads "99+" and the whole number is
    // kept for the tooltip, so nothing is lost by shortening it.
    [TestMethod]
    public void ACountPastNinetyNine_Reads99Plus_WithTheWholeNumberOnHover()
    {
        Assert.AreEqual("99", Counts.Short(99));
        Assert.IsNull(Counts.Whole(99));

        Assert.AreEqual("99+", Counts.Short(100));
        Assert.AreEqual("1,204", Counts.Whole(1204));
        Assert.AreEqual("Releases (99+)", Counts.Labelled("Releases", 1204));
        Assert.AreEqual("Releases", Counts.Labelled("Releases", 0));
    }
}
