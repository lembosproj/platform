using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A torn-down environment's foundation as a tile in "At a glance": it says nothing stands, in place of the last build,
/// and offers Rebuild, which brings back what the teardown took.
/// </summary>
[TestClass]
public class TornDownFigureTests : PortalTestContext
{
    private static IGetEnvironment_Environment_Rebuild Rebuild(string? refusal = null, params string[] slots) =>
        Stub.Of<IGetEnvironment_Environment_Rebuild>(new
        {
            SlotNames = (IReadOnlyList<string>)slots,
            TornDownAt = (DateTimeOffset?)DateTimeOffset.UtcNow.AddHours(-2),
            Refusal = refusal
        });

    // Why: in the AKS test the page read "Last build Succeeded" over an environment that no longer stood, and the way
    // back was a Recreate found only on each slot. The tile says the foundation is torn down, and when, and offers
    // Rebuild in the same place.
    [TestMethod]
    public void ATornDownFoundation_ReadsAsTornDown_AndOffersRebuild()
    {
        // Given
        Holding(PermissionNames.DeliveryEnvironmentInstancesWrite);
        var asked = 0;

        // When
        var figure = Render<TornDownFigure>(parameters => parameters
            .Add(f => f.Rebuild, Rebuild(null, "eu", "us"))
            .Add(f => f.OnRebuild, () => asked++));
        figure.Find("button").Click();

        // Then
        Assert.AreEqual("torn down", figure.Find(".stat-figure-value").TextContent.Trim());
        Assert.AreEqual("2 h ago", figure.Find(".stat-figure-detail").TextContent.Trim());
        StringAssert.Contains(figure.Instance.Explained, "Rebuild builds the foundation and slots 'eu' and 'us' again");
        Assert.AreEqual(1, asked);
    }

    // Why: the server refuses a Rebuild it cannot make; the tile says why and does not offer what would be refused.
    [TestMethod]
    public void ARebuildTheServerRefuses_SaysWhy_AndIsNotOffered()
    {
        Holding(PermissionNames.DeliveryEnvironmentInstancesWrite);

        var figure = Render<TornDownFigure>(parameters => parameters
            .Add(f => f.Rebuild, Rebuild("'shop/sandbox' is archived, so nothing new is built in it. Restore it first.")));

        StringAssert.Contains(figure.Instance.Explained, "is archived");
        Assert.IsTrue(figure.Find("button").HasAttribute("disabled"));
    }

    // Why: Rebuild builds what a person may not build without the right to; the tile still says what stands.
    [TestMethod]
    public void WithoutTheRightToBuild_TheTileOffersNoRebuild()
    {
        var figure = Render<TornDownFigure>(parameters => parameters.Add(f => f.Rebuild, Rebuild(null, "eu")));

        Assert.AreEqual("torn down", figure.Find(".stat-figure-value").TextContent.Trim());
        Assert.IsEmpty(figure.FindAll("button"));
    }
}
