using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// The path a spec version's release walks where the version declares none: its environments a stage at a time
/// (ADR015).
/// </summary>
[TestClass]
public class IntentReleasePathTests
{
    private static Environment Named(string name, EnvironmentStage stage) =>
        new(QualifiedName.In("northwind", name), EnvironmentType.Dedicated, stage, Guid.CreateVersion7(), null, null);

    private static PlacementIntent Wanting(params Environment[] environments) =>
        new([.. environments.Select(environment => new PlacementIntentEntry(environment.ToRef(), ["default"]))]);

    // Why: a version that says where it stands and not in what order still has the order every reader expects —
    // applying it everywhere at once put a change in production in the moment it first met anything.
    [TestMethod]
    public void AVersionWithNoPath_WalksItsEnvironments_LowestStageFirst()
    {
        // Given
        var prod = Named("prod", EnvironmentStage.Production);
        var sandbox = Named("sandbox", EnvironmentStage.Development);

        // When
        var path = IntentReleasePath.For(Wanting(prod, sandbox), [prod, sandbox])!;

        // Then
        Assert.AreSequenceEqual(["northwind-sandbox", "northwind-prod"], [.. path.Nodes.Select(node => node.Key)]);
        Assert.IsNull(path.Edges.Single(edge => edge.ToKey == "northwind-sandbox").FromKey);
        Assert.AreEqual("northwind-sandbox", path.Edges.Single(edge => edge.ToKey == "northwind-prod").FromKey);
    }

    // Why: two environments of one stage are alongside each other, and the stage after waits for both — chaining
    // them would invent an order between equals.
    [TestMethod]
    public void EnvironmentsOfOneStage_GoTogether_AndTheNextStageWaitsForBoth()
    {
        // Given
        var eu = Named("dev-eu", EnvironmentStage.Development);
        var us = Named("dev-us", EnvironmentStage.Development);
        var prod = Named("prod", EnvironmentStage.Production);

        // When
        var path = IntentReleasePath.For(Wanting(eu, us, prod), [eu, us, prod])!;

        // Then
        Assert.AreEqual(2, path.Edges.Count(edge => edge.FromKey is null));
        Assert.AreSequenceEqual(
            ["northwind-dev-eu", "northwind-dev-us"],
            [.. path.Edges.Where(edge => edge.ToKey == "northwind-prod").Select(edge => edge.FromKey)], SequenceOrder.InAnyOrder);
    }

    // Why: a version that names nowhere, or only environments since gone, has nothing to walk — a release of it
    // would sit Ready for ever.
    [TestMethod]
    public void AVersionThatNamesNowhere_HasNoPath()
    {
        var gone = Named("gone", EnvironmentStage.Test);

        Assert.IsNull(IntentReleasePath.For(null, []));
        Assert.IsNull(IntentReleasePath.For(Wanting(gone), []));
    }

    // Why: a path node is an environment, entered once. An environment's slots, however its order runs, are one node:
    // the order between them is the environment's, and a release reads it when it lays itself out.
    [TestMethod]
    public void AnOrderedEnvironment_IsOneNode()
    {
        // Given
        var dev = Named("dev", EnvironmentStage.Development);
        var prod = Named("prod", EnvironmentStage.Production);
        var target = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());
        prod.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(target), [], false,
            [new SlotDefinition("eu-west", null), new SlotDefinition("eu-north", null, dependsOn: ["eu-west"])], [], [], null, null);

        // When
        var path = IntentReleasePath.For(new PlacementIntent(
            [new PlacementIntentEntry(dev.ToRef(), ["default"]), new PlacementIntentEntry(prod.ToRef(), ["eu-north", "eu-west"])]),
            [dev, prod])!;

        // Then
        Assert.AreSequenceEqual(["northwind-dev", "northwind-prod"], [.. path.Nodes.Select(node => node.Key)]);
        Assert.AreSequenceEqual(
            [(null, "northwind-dev"), ("northwind-dev", "northwind-prod")],
            [.. path.Edges.Select(edge => ((string?)edge.FromKey, edge.ToKey))]);
    }
}
