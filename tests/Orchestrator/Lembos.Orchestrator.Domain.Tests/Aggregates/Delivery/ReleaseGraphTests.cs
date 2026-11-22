using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// The ordered, gated progression a version's builds walk. A graph rather than a sequence, because a
/// production fan-out across regions branches — and every invariant here exists because the failure it
/// prevents is silent: a stage nothing can reach, a loop that makes "where has this been" meaningless,
/// a gate that passes by doing nothing.
/// </summary>
[TestClass]
public class ReleaseGraphTests
{
    private static EntityRef AnEnvironment() =>
        EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static ReleaseNode Node(string key) => new(key, AnEnvironment());

    // ── Shape ──

    // Why: a release enters somewhere. Without an entry edge every node is unreachable, and the graph
    // describes a pipeline nothing can ever be put into.
    [TestMethod]
    public void AGraphWithNoEntryPoint_IsRefused()
    {
        var orphanLoop = () => new ReleaseGraph(
            [Node("dev"), Node("prod")],
            [new ReleaseEdge("dev", "prod")]);

        var error = Assert.ThrowsExactly<OrchestratorDomainException>(orphanLoop);
        Assert.Contains("entry point", error.Message);
    }

    // Why: a node nothing can reach is a promotion target that can never be promoted to — an editing
    // mistake every time, and silent unless it is checked.
    [TestMethod]
    public void ANodeNothingCanReach_IsRefused()
    {
        var stranded = () => new ReleaseGraph(
            [Node("dev"), Node("prod"), Node("forgotten")],
            [new ReleaseEdge(null, "dev"), new ReleaseEdge("dev", "prod")]);

        var error = Assert.ThrowsExactly<OrchestratorDomainException>(stranded);
        Assert.Contains("forgotten", error.Message);
    }

    // Why: a release moves toward production. A loop would make "where has this been" unanswerable,
    // and a VerifiedBelow gate could answer yes because of the loop rather than because of a promotion.
    [TestMethod]
    public void ACycle_IsRefused()
    {
        var loop = () => new ReleaseGraph(
            [Node("dev"), Node("test")],
            [
                new ReleaseEdge(null, "dev"),
                new ReleaseEdge("dev", "test"),
                new ReleaseEdge("test", "dev")
            ]);

        var error = Assert.ThrowsExactly<OrchestratorDomainException>(loop);
        Assert.Contains("cycle", error.Message);
    }

    // Why: a key is how a promotion names where it happened, so two nodes sharing one would make the
    // record ambiguous — and the record is the thing a release exists to keep.
    [TestMethod]
    public void TwoNodesSharingAKey_AreRefused()
    {
        var duplicate = () => new ReleaseGraph(
            [Node("prod"), Node("prod")],
            [new ReleaseEdge(null, "prod")]);

        Assert.ThrowsExactly<OrchestratorDomainException>(duplicate);
    }

    // Why: an edge naming a node that is not in the graph is a typo, and one that resolved to nothing
    // would simply never be walked.
    [TestMethod]
    public void AnEdgeToANodeThatIsNotThere_IsRefused()
    {
        var dangling = () => new ReleaseGraph(
            [Node("dev")],
            [new ReleaseEdge(null, "dev"), new ReleaseEdge("dev", "staging")]);

        Assert.ThrowsExactly<OrchestratorDomainException>(dangling);
    }

    // Why: a branch is the whole reason this is a graph. Two edges out of one node is a production
    // fan-out, and a structure that refused it would force a rollout by destination into a straight line.
    [TestMethod]
    public void TwoEdgesOutOfOneNode_AreAllowed()
    {
        var graph = new ReleaseGraph(
            [Node("staging"), Node("prod-eu"), Node("prod-us")],
            [
                new ReleaseEdge(null, "staging"),
                new ReleaseEdge("staging", "prod-eu"),
                new ReleaseEdge("staging", "prod-us")
            ]);

        Assert.HasCount(2, graph.EdgesFrom("staging"));
        Assert.AreEqual("staging", graph.EntryNodes.Single().Key);
    }

    // ── On the version ──

    // Why (ADR015): with one Run for every subject, a new major version of a database is exactly
    // the change an author wants in dev before production, behind an approval — so a resource walks a graph too,
    // walked by its spec version rather than by a release.
    [TestMethod]
    public void AResourceMayWalkAReleaseGraph()
    {
        var spec = new InstanceSpec(
            InstanceSpecType.Resource,
            EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()),
            Guid.CreateVersion7(), null);

        var version = spec.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            null, null, null,
            releaseGraph: new ReleaseGraph([Node("prod")], [new ReleaseEdge(null, "prod")]));

        Assert.IsNotNull(version.ReleaseGraph);
    }

    // Why: the hash says whether two versions declare the same thing, and two versions differing only
    // in the order they reach production ship differently.
    [TestMethod]
    public void TwoVersionsDifferingOnlyInTheirGraphHashDifferently()
    {
        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()),
            Guid.CreateVersion7(), null);

        var validatedAgainst =
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

        var inTurn = spec.DraftNewVersion(
            "1.0.0", validatedAgainst, null, null, null,
            releaseGraph: new ReleaseGraph(
                [Node("staging"), Node("prod")],
                [new ReleaseEdge(null, "staging"), new ReleaseEdge("staging", "prod")]));

        var alongside = spec.DraftNewVersion(
            "1.0.1", validatedAgainst, null, null, null,
            releaseGraph: new ReleaseGraph(
                [Node("staging"), Node("prod")],
                [new ReleaseEdge(null, "staging"), new ReleaseEdge(null, "prod")]));

        Assert.AreNotEqual(inTurn.ContentHash, alongside.ContentHash);
    }
}
