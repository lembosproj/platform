using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// What stands at an instance is the instance's to say (ADR005): each completed apply's deployment, and how each before
/// it stopped standing.
/// </summary>
[TestClass]
public class DeploymentTests
{
    private static readonly EntityRef Environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static WorkloadInstance APlacement() =>
        WorkloadInstance.For(
            InstanceType.Resource, EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()), Environment,
            Guid.CreateVersion7(), "eu",
            new DesiredState(EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null, null, null, null),
            Guid.CreateVersion7(), null);

    private static Deployment Deployed(DateTimeOffset at, EntityRef? madeBy = null) =>
        new(madeBy ?? EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), at, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            BlueprintToolType.Terraform, new TerraformContext(TerraformState.Platform, "env/eu/resource", []), null, null, null,
            null, """{"endpoint":"db.internal"}""", ["password"]);

    // Why: a page links where a placement answers, so only a real web address counts. A bare host has no scheme or port
    // of its own, and a sensitive output must not reach a page as a link because its text looks like one. The url comes
    // first wherever it was published, since it is the address a reader looks for.
    [TestMethod]
    public void ADeploymentsAddresses_AreItsHttpOutputs_AndNeverASensitiveOne()
    {
        // Given
        var deployment = Deployed(DateTimeOffset.UtcNow) with
        {
            Outputs = """
                {"console":"https://console.example.com/x","url":"http://order-api.sandbox.northwind.dev.localhost:4480",
                 "ingressHost":"order-api.sandbox.northwind.dev.localhost","dsn":"https://user:secret@db.example.com","port":8080,
                 "ftp":"ftp://files.example.com"}
                """,
            SensitiveOutputNames = ["dsn"]
        };

        // When
        var addresses = deployment.Addresses();

        // Then
        Assert.AreSequenceEqual(
            [("url", "http://order-api.sandbox.northwind.dev.localhost:4480"), ("console", "https://console.example.com/x")],
            [.. addresses]);
        Assert.IsEmpty((Deployed(DateTimeOffset.UtcNow) with { Outputs = null }).Addresses());
    }

    // Why: what stands is the newest deployment, and the one it took the place of says so — a reader asking "what
    // stood here before" otherwise finds two that both claim to stand.
    [TestMethod]
    public void ANewDeployment_StandsInPlaceOfTheLast_WhichReadsAsReplaced()
    {
        // Given
        var instance = APlacement();
        var first = Deployed(DateTimeOffset.UtcNow.AddHours(-1));
        instance.RecordDeployment(first, rollsBack: false, null);

        // When
        var second = Deployed(DateTimeOffset.UtcNow);
        instance.RecordDeployment(second, rollsBack: false, null);

        // Then
        Assert.AreEqual(second.MadeBy, instance.Deployment!.MadeBy);
        var replaced = instance.Deployments[0];
        Assert.AreEqual(DeploymentEnding.Replaced, replaced.Ending);
        Assert.AreEqual(second.MadeBy, replaced.EndedBy);
        Assert.AreEqual(second.DeployedAt, replaced.EndedAt);
    }

    // Why: a rollback reverses what stood; read as merely replaced, the reversed build would look like one somebody
    // could roll forward to rather than one that was taken back.
    [TestMethod]
    public void ARollback_EndsWhatStood_AsRolledBack()
    {
        // Given
        var instance = APlacement();
        instance.RecordDeployment(Deployed(DateTimeOffset.UtcNow.AddHours(-1)), rollsBack: false, null);

        // When
        instance.RecordDeployment(Deployed(DateTimeOffset.UtcNow), rollsBack: true, null);

        // Then
        Assert.AreEqual(DeploymentEnding.RolledBack, instance.Deployments[0].Ending);
    }

    // Why: a teardown leaves nothing standing; anything still reading as standing would hand a binding outputs of a
    // database that is gone, and a teardown what it needs to destroy something already taken away.
    [TestMethod]
    public void ATeardown_LeavesNothingStanding()
    {
        // Given
        var instance = APlacement();
        instance.RecordDeployment(Deployed(DateTimeOffset.UtcNow.AddHours(-1)), rollsBack: false, null);
        var teardown = EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7());

        // When
        instance.Decommission(teardown, DateTimeOffset.UtcNow, null);

        // Then
        Assert.IsNull(instance.Deployment);
        Assert.AreEqual(DeploymentEnding.Decommissioned, instance.Deployments.Single().Ending);
        Assert.AreEqual(teardown, instance.Deployments.Single().EndedBy);
    }

    // Why: a completion is delivered again on a retry (ADR007); recorded twice, it would end itself as replaced and
    // leave nothing standing.
    [TestMethod]
    public void TheSameDeployment_RecordedAgain_ChangesNothing()
    {
        // Given
        var instance = APlacement();
        var deployed = Deployed(DateTimeOffset.UtcNow);
        instance.RecordDeployment(deployed, rollsBack: false, null);
        var token = instance.ConcurrencyToken;

        // When
        instance.RecordDeployment(deployed, rollsBack: false, null);

        // Then
        Assert.AreEqual(deployed.MadeBy, instance.Deployment!.MadeBy);
        Assert.HasCount(1, instance.Deployments);
        Assert.AreEqual(token, instance.ConcurrencyToken);
    }

    // Why: the history is bounded so an instance deployed every hour does not grow without end — and what it forgets
    // is what ended longest ago, never what stands.
    [TestMethod]
    public void TheHistory_KeepsTheNewest_AndWhatStands()
    {
        // Given
        var instance = APlacement();
        var start = DateTimeOffset.UtcNow.AddDays(-1);

        // When
        for (var hour = 0; hour < Instance.DeploymentsKept + 5; hour++)
            instance.RecordDeployment(Deployed(start.AddHours(hour)), rollsBack: false, null);

        // Then
        Assert.HasCount(Instance.DeploymentsKept, instance.Deployments);
        Assert.AreSame(instance.Deployments[^1], instance.Deployment);
        Assert.AreEqual(start.AddHours(5), instance.Deployments[0].DeployedAt);
    }

    // Why: a deployment is recorded as it is made; one recorded already ended would stand nowhere and end nothing.
    [TestMethod]
    public void ADeploymentAlreadyEnded_IsRefused()
    {
        var instance = APlacement();
        var ended = Deployed(DateTimeOffset.UtcNow) with { Ending = DeploymentEnding.Replaced };

        Assert.ThrowsExactly<OrchestratorDomainException>(() => instance.RecordDeployment(ended, rollsBack: false, null));
    }
    // Why: the AKS test waited out a database's ten-minute grace, and held up its environment's teardown with it,
    // although its only release had failed and nothing was ever built. A grace protects what stands; where nothing
    // stands there is nothing to protect. An apply that failed before it made anything leaves a state with no
    // resources, and that is the same.
    [TestMethod]
    public void GraceBeforeDestroy_IsTheRetentionsGrace_OnlyWhereSomethingStands()
    {
        // Given
        var retention = new RetentionPolicy(deletionProtected: false, TimeSpan.FromMinutes(10), snapshotBeforeDecommission: false);
        var neverBuilt = APlacement();
        var built = APlacement();
        built.RecordDeployment(Deployed(DateTimeOffset.UtcNow), rollsBack: false, null);

        // When / Then
        Assert.IsNull(neverBuilt.GraceBeforeDestroy(retention, stateHoldsNothing: false));
        Assert.AreEqual(TimeSpan.FromMinutes(10), built.GraceBeforeDestroy(retention, stateHoldsNothing: false));
        Assert.IsNull(built.GraceBeforeDestroy(retention, stateHoldsNothing: true));
        Assert.IsNull(built.GraceBeforeDestroy(retention: null, stateHoldsNothing: false));
    }

    // Why: a preview planned before an apply or a teardown planned against a state that is gone. The first change
    // after it planned is when it went stale, and whether something was built or taken away is why.
    [TestMethod]
    public void FirstChangeSince_IsTheFirstApplyOrTeardownAfterTheTime()
    {
        // Given
        var instance = APlacement();
        var planned = DateTimeOffset.UtcNow.AddHours(-2);
        instance.RecordDeployment(Deployed(planned.AddHours(-1)), rollsBack: false, null);
        var tornDownAt = planned.AddMinutes(30);
        instance.Decommission(EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), tornDownAt, null);

        // When
        var change = instance.FirstChangeSince(planned);

        // Then
        Assert.AreEqual(new StandingChange(tornDownAt, TornDown: true), change);
        Assert.IsNull(instance.FirstChangeSince(tornDownAt));

        var rebuiltAt = tornDownAt.AddMinutes(30);
        instance.RecordDeployment(Deployed(rebuiltAt), rollsBack: false, null);
        Assert.AreEqual(new StandingChange(rebuiltAt, TornDown: false), instance.FirstChangeSince(tornDownAt));
    }
}
