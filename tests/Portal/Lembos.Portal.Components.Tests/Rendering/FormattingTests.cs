using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>Time and references, each said one way everywhere.</summary>
[TestClass]
public class FormattingTests : PortalTestContext
{
    private static readonly DateTimeOffset Now = new(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void RelativeTime_SaysHowLongAgo_InOneVocabulary()
    {
        Assert.AreEqual("just now", RelativeTime.Ago(Now.AddSeconds(-20), Now));
        Assert.AreEqual("5 min ago", RelativeTime.Ago(Now.AddMinutes(-5), Now));
        Assert.AreEqual("3 h ago", RelativeTime.Ago(Now.AddHours(-3), Now));
        Assert.AreEqual("12 d ago", RelativeTime.Ago(Now.AddDays(-12), Now));
    }

    // Why: a few seconds ahead is two clocks disagreeing, not the future. Further ahead is a grace or a window,
    // and "just now" would misstate the one thing it is there to say.
    [TestMethod]
    public void RelativeTime_TellsClockSkewFromTheFuture()
    {
        Assert.AreEqual("just now", RelativeTime.Ago(Now.AddSeconds(30), Now));
        Assert.AreEqual("scheduled", RelativeTime.Ago(Now.AddHours(2), Now));
    }

    // Why: ADR017 — a reference is a link to what it names, never an eight-character prefix nobody can click.
    [TestMethod]
    public void EntityRef_LinksToWhatItNames()
    {
        var id = Guid.Parse("01a0fd9c-2fec-77f1-bd92-34c077bdfd26");

        var cut = Render<EntityRef>(parameters => parameters
            .Add(reference => reference.Type, EntityTypes.ExecutionTargets)
            .Add(reference => reference.Id, id));

        var link = cut.Find("a");
        Assert.AreEqual(EntityTypes.ExecutionTargets.HrefFor(id), link.GetAttribute("href"));
        Assert.Contains("01a0fd9c", link.TextContent);
        Assert.AreEqual(id.ToString(), link.GetAttribute("title"));
    }

    [TestMethod]
    public void EntityRef_PrefersTheName_AndIsTextWhereThereIsNoPageToLinkTo()
    {
        var id = Guid.NewGuid();

        var named = Render<EntityRef>(parameters => parameters
            .Add(reference => reference.Type, EntityTypes.Components)
            .Add(reference => reference.Id, id)
            .Add(reference => reference.Name, "checkout/cart-service"));
        Assert.AreEqual("checkout/cart-service", named.Find("a").TextContent);

        var run = Render<EntityRef>(parameters => parameters.Add(reference => reference.Id, id));
        Assert.IsEmpty(run.FindAll("a"));
        Assert.AreEqual(EntityRef.ShortId(id), run.Find("span").TextContent);
    }
}
