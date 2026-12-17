using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// What a torn-down environment's page says in place of its last build: nothing stands, a publish alone builds nothing,
/// and Rebuild brings back what the teardown took.
/// </summary>
[TestClass]
public class EnvironmentRebuildNoticeTests : PortalTestContext
{
    private static IGetEnvironment_Environment_Rebuild Rebuild(string? refusal = null, params string[] slots) =>
        Stub.Of<IGetEnvironment_Environment_Rebuild>(new
        {
            SlotNames = (IReadOnlyList<string>)slots,
            TornDownAt = (DateTimeOffset?)DateTimeOffset.UtcNow.AddHours(-2),
            Refusal = refusal
        });

    // Why: in the AKS test the page read "Last build Succeeded" over an environment that no longer stood, and the way
    // back was a Recreate found only on each slot. The page says it is torn down, what Rebuild builds, and offers it.
    [TestMethod]
    public void ATornDownEnvironment_SaysWhatRebuildBuilds_AndOffersIt()
    {
        // Given
        Holding(PermissionNames.DeliveryEnvironmentInstancesWrite);
        var asked = 0;

        // When
        var notice = Render<EnvironmentRebuildNotice>(parameters => parameters
            .Add(n => n.Rebuild, Rebuild(null, "eu", "us"))
            .Add(n => n.OnRebuild, () => asked++));
        notice.Find("button").Click();

        // Then
        StringAssert.Contains(notice.Find(".rebuild-notice").TextContent, "publishing builds nothing here");
        StringAssert.Contains(notice.Find(".rebuild-notice").TextContent, "Rebuild builds the foundation and slots 'eu' and 'us' again.");
        Assert.AreEqual(1, asked);
    }

    // Why: the server refuses a Rebuild it cannot make; the page says why and does not offer what would be refused.
    [TestMethod]
    public void ARebuildTheServerRefuses_SaysWhy_AndIsNotOffered()
    {
        Holding(PermissionNames.DeliveryEnvironmentInstancesWrite);

        var notice = Render<EnvironmentRebuildNotice>(parameters => parameters
            .Add(n => n.Rebuild, Rebuild("'shop/sandbox' is archived, so nothing new is built in it. Restore it first.")));

        StringAssert.Contains(notice.Find(".rebuild-notice").TextContent, "is archived");
        Assert.IsTrue(notice.Find("button").HasAttribute("disabled"));
    }

    // Why: Rebuild builds what a person may not build without the right to; the notice still says what stands.
    [TestMethod]
    public void WithoutTheRightToBuild_TheNoticeOffersNoRebuild()
    {
        var notice = Render<EnvironmentRebuildNotice>(parameters => parameters.Add(n => n.Rebuild, Rebuild(null, "eu")));

        StringAssert.Contains(notice.Find(".rebuild-notice").TextContent, "slot 'eu'");
        Assert.IsEmpty(notice.FindAll("button"));
    }
}
