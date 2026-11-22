using Bunit;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Shared.Versions;

namespace Lembos.Portal.Components.Tests.Rendering;

[TestClass]
public class NoVersionYetTests : PortalTestContext
{
    // Why: a tab with no versions said so as an information notice with a button under it, stretched across the box,
    // while a tab with no releases said it as every empty list does. Two ways of saying "there is none" read as two
    // different states.
    [TestMethod]
    public void NoVersions_ReadsAsEveryEmptyList_WithTheActUnderIt()
    {
        Holding(PermissionNames.InfrastructureBlueprintsWrite);

        var cut = Render<NoVersionYet>(parameters => parameters
            .Add(empty => empty.Message, "Nothing can be built from this blueprint until a version is published.")
            .Add(empty => empty.Permission, PermissionNames.InfrastructureBlueprintsWrite));

        var state = cut.Find(".empty-state");
        Assert.AreEqual("No versions yet", state.QuerySelector(".empty-state-title")!.TextContent.Trim());
        Assert.Contains("until a version is published", state.QuerySelector(".empty-state-description")!.TextContent);
        Assert.AreEqual("New version", state.QuerySelector("button")!.TextContent.Trim());
        Assert.IsEmpty(cut.FindAll(".mud-alert"));
    }
}
