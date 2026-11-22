using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Environments;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>Whether an environment has anything to tear down: the one rule the command refuses by and a page reads.</summary>
[TestClass]
public class EnvironmentTeardownTests
{
    // Why: a page offered a teardown of an environment whose slots and foundation were already gone, with every step it
    // would take, and the server refused it only once it was confirmed.
    [TestMethod]
    public void NothingStanding_IsRefused()
    {
        Assert.AreEqual("Nothing stands in 'platform/non-prod' to tear down.",
            EnvironmentTeardown.Refusal("platform/non-prod", [InstanceLifecycle.Terminated], foundationStands: false));
        Assert.IsNotNull(EnvironmentTeardown.Refusal("platform/non-prod", [], foundationStands: false), "nothing was built");
    }

    // Why: a slot going away, or the foundation left after its slots were torn down one by one, still has a teardown
    // to finish; refusing it would leave the landing zone standing with no way to take it.
    [TestMethod]
    public void ASlotOrTheFoundationStanding_IsNotRefused()
    {
        Assert.IsNull(EnvironmentTeardown.Refusal("platform/non-prod", [InstanceLifecycle.Terminated], foundationStands: true));
        Assert.IsNull(EnvironmentTeardown.Refusal("platform/non-prod", [InstanceLifecycle.Terminating], foundationStands: false));
        Assert.IsNull(EnvironmentTeardown.Refusal("platform/non-prod", [InstanceLifecycle.Live], foundationStands: false));
    }
}
