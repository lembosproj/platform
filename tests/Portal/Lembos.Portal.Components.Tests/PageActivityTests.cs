using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

[TestClass]
public class PageActivityTests
{
    // Why: the page the reader left can still finish its read. Its end must not stop the bar for the page that
    // replaced it, which is still reading.
    [TestMethod]
    public void AnEarlierPagesEnd_DoesNotStopALaterPagesRead()
    {
        // Given
        var activity = new PageActivity();
        object left = new(), current = new();
        activity.Started(left);
        activity.Started(current);

        // When
        activity.Ended(left);

        // Then
        Assert.IsTrue(activity.Reading);

        activity.Ended(current);
        Assert.IsFalse(activity.Reading);
    }

    [TestMethod]
    public void EachChange_IsAnnounced_ButARepeatedStartIsNot()
    {
        // Given
        var activity = new PageActivity();
        var page = new object();
        var changes = 0;
        activity.Changed += () => changes++;

        // When
        activity.Started(page);
        activity.Started(page);
        activity.Ended(page);
        activity.Ended(page);

        // Then
        Assert.AreEqual(2, changes);
    }
}
