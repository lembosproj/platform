using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Which placements a rollout may be asked for.
/// </summary>
/// <remarks>
/// The rule behind one button, and worth writing down because both ends of it are easy to get wrong in
/// opposite directions: refusing Pending would refuse a component's *first* deployment, and allowing
/// Terminating would offer to install into something being emptied.
/// </remarks>
[TestClass]
public class InstanceLifecycleTests
{
    // Why: Pending is intent recorded with nothing running yet, which is exactly the state a component
    // is in before its first rollout. The deployment is what makes it Live.
    [TestMethod]
    public void APendingPlacement_AcceptsARollout()
    {
        Assert.IsTrue(InstanceLifecycles.AcceptsRollout(InstanceLifecycle.Pending));
        Assert.IsTrue(InstanceLifecycles.AcceptsRollout(InstanceLifecycle.Live));
    }

    // Why: a slot being drained is one work is being moved off. Installing into it would undo that, and
    // the server refuses it — so offering the action would be offering one that fails.
    [TestMethod]
    public void ATerminatingOrTerminatedPlacement_DoesNot()
    {
        Assert.IsFalse(InstanceLifecycles.AcceptsRollout(InstanceLifecycle.Terminating));
        Assert.IsFalse(InstanceLifecycles.AcceptsRollout(InstanceLifecycle.Terminated));
    }

    // Why: no lifecycle is nothing read yet. Offering an action on it would be guessing, and the safe guess
    // is the one that shows nothing. (A lifecycle the server adds no longer reaches here as an unknown word:
    // the generated client refuses it, and the exhaustive switches fail the Portal's build instead.)
    [TestMethod]
    public void AnAbsentLifecycle_DoesNot()
    {
        Assert.IsFalse(InstanceLifecycles.AcceptsRollout(null));
    }
}
