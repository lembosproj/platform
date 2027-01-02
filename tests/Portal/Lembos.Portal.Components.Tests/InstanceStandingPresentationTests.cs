using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

[TestClass]
public class InstanceStandingPresentationTests
{
    // Why: a title hides the lifecycle where the standing says it. Hidden in any other case, the page loses a fact: a
    // live placement that drifted would no longer say that it is live.
    [TestMethod]
    public void OnlyAStandingAboutTheTeardown_MakesTheLifecycleARepeat()
    {
        var repeats =
            from standing in Enum.GetValues<StandingStatus>()
            from lifecycle in Enum.GetValues<InstanceLifecycle>()
            where InstanceStandingPresentation.Says(standing, lifecycle)
            select (standing, lifecycle);

        CollectionAssert.AreEquivalent(
            new[]
            {
                (StandingStatus.TornDown, InstanceLifecycle.TornDown),
                (StandingStatus.TearingDown, InstanceLifecycle.TearingDown),
                (StandingStatus.TeardownStopped, InstanceLifecycle.TearingDown)
            },
            repeats.ToList());

        Assert.IsFalse(InstanceStandingPresentation.Says(null, InstanceLifecycle.TornDown));
    }
}
