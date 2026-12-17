using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A torn-down environment, said at the top of "At a glance": what happened, what it means, and Rebuild, which brings back what
/// the teardown took.
/// </summary>
[TestClass]
public class TornDownAlertTests : PortalTestContext
{
    private static IGetEnvironment_Environment_Rebuild Rebuild(string? refusal = null, params string[] slots) =>
        Stub.Of<IGetEnvironment_Environment_Rebuild>(new
        {
            SlotNames = (IReadOnlyList<string>)slots,
            TornDownAt = (DateTimeOffset?)DateTimeOffset.UtcNow.AddHours(-2),
            Refusal = refusal
        });

    // Why: in the AKS test the page read "Last build Succeeded" over an environment that no longer stood, and the way
    // back was a Recreate found only on each slot. The alert says the environment is torn down, and when, what that
    // means, and offers Rebuild in the same place.
    [TestMethod]
    public void ATornDownEnvironment_SaysWhatHappened_AndOffersRebuild()
    {
        // Given
        Holding(PermissionNames.DeliveryEnvironmentInstancesWrite);
        var asked = 0;

        // When
        var alert = Render<TornDownAlert>(parameters => parameters
            .Add(a => a.Rebuild, Rebuild(null, "eu", "us"))
            .Add(a => a.OnRebuild, () => asked++));
        alert.Find("button").Click();

        // Then
        Assert.AreEqual("Torn down 2 h ago", alert.Find(".torn-down-alert-title").TextContent.Trim());
        StringAssert.Contains(alert.Find(".torn-down-alert-detail").TextContent,
            "Rebuild builds the foundation and slots 'eu' and 'us' again, as one build.");
        Assert.AreEqual(1, asked);
    }

    // Why: the server refuses a Rebuild it cannot make; the alert says why and does not offer what would be refused.
    [TestMethod]
    public void ARebuildTheServerRefuses_SaysWhy_AndIsNotOffered()
    {
        Holding(PermissionNames.DeliveryEnvironmentInstancesWrite);

        var alert = Render<TornDownAlert>(parameters => parameters
            .Add(a => a.Rebuild, Rebuild("'shop/sandbox' is archived, so nothing new is built in it. Restore it first.")));

        StringAssert.Contains(alert.Find(".torn-down-alert-detail").TextContent, "is archived");
        Assert.IsTrue(alert.Find("button").HasAttribute("disabled"));
    }

    // Why: Rebuild builds what a person may not build without the right to; the alert still says what happened.
    [TestMethod]
    public void WithoutTheRightToBuild_TheAlertOffersNoRebuild()
    {
        var alert = Render<TornDownAlert>(parameters => parameters.Add(a => a.Rebuild, Rebuild(null, "eu")));

        StringAssert.Contains(alert.Find(".torn-down-alert-detail").TextContent, "slot 'eu'");
        Assert.IsEmpty(alert.FindAll("button"));
    }
}
