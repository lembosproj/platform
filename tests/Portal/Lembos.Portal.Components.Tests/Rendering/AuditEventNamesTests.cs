using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The Event filter's names, as the address keeps them.</summary>
[TestClass]
public class AuditEventNamesTests
{
    // Why: the address is the filter (ADR017). A link with two events must open on both, and none must leave no key.
    [TestMethod]
    public void TheNames_RoundTripThroughTheAddress()
    {
        var names = AuditEventNames.Parse("component-created, component-renamed,component-created");

        Assert.AreSequenceEqual(["component-created", "component-renamed"], [.. names]);
        Assert.AreEqual("component-created,component-renamed", AuditEventNames.Format(names));
        Assert.IsNull(AuditEventNames.Format([]));
        Assert.IsEmpty(AuditEventNames.Parse(null));
    }
}
