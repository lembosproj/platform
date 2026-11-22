using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// Returning a component's instance to an earlier deployment (ADR012): what to deploy, where, and what it ends are read
/// from the instance, so a rollback cannot be asked for with the wrong build. It is a release workflow, an apply like
/// any other.
/// </summary>
[TestClass]
public class RollbackTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>
    /// The scenario with its component placed by a published spec, and two deployments recorded on its placement: an
    /// earlier one of the scenario's build, and the one that stands, of another build.
    /// </summary>
    private async Task<(DeliveryScenario Scenario, Deployment Earlier, Deployment Standing)> SeedAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        _database.Context.PlacementRules.Add(TestData.PlacementRule(
            scenario.OwnerId, scenario.ActorId, "floor", environment: EnvironmentSelector.Any));

        var spec = new InstanceSpec(
            InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        var version = spec.PublishNewVersion(
            "1.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId, null,
            intent: PlacementIntent.Of(new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName])));
        _database.Context.InstanceSpecs.Add(spec);

        var newer = TestData.Artifact(
            scenario.OwnerId, scenario.ActorId, scenario.Component.Id, digest: "sha256:" + new string('9', 64), tag: "1.5.0");
        _database.Context.Artifacts.Add(newer);

        var specVersion = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, version.Id);
        var earlier = Deployed(scenario, scenario.Artifact.ToRef(), specVersion, DateTimeOffset.UtcNow.AddHours(-2));
        var standing = Deployed(scenario, newer.ToRef(), specVersion, DateTimeOffset.UtcNow.AddHours(-1));
        scenario.Placement.RecordDeployment(earlier, rollsBack: false, scenario.ActorId);
        scenario.Placement.RecordDeployment(standing, rollsBack: false, scenario.ActorId);

        await _database.Context.SaveChangesAsync();
        return (scenario, earlier, standing);
    }

    private static Deployment Deployed(DeliveryScenario scenario, EntityRef artifact, EntityRef specVersion, DateTimeOffset at) =>
        new(EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), at, scenario.BlueprintVersionRef(),
            BlueprintToolType.Terraform, new TerraformContext(TerraformState.Platform, "env/eu/component", []), null, artifact,
            specVersion, null, null, []);

    private async Task<Guid> RollBackToAsync(DeliveryScenario scenario, Guid madeById)
    {
        await using var writing = _database.NewContext();

        var id = await new RollBackToDeploymentCommandHandler(
                new InstanceSpecRepository(writing),
                new ResourceRepository(writing),
                new SoftwareSystemRepository(writing),
                new PlacementRuleRepository(writing),
                new ComponentRepository(writing),
                new EnvironmentRepository(writing),
                new EnvironmentInstanceRepository(writing),
                new WorkloadInstanceRepository(writing),
                new ArtifactRepository(writing),
                new BlueprintRepository(writing),
                new ExecutionTargetRepository(writing),
                new InstanceWorkflowStarter(
                    new WorkflowRepository(writing), new GroupExecutionRepository(writing),
                    DeliveryScenario.PolicyCheck(writing)),
                new TestPrincipal(scenario.ActorId),
                new TestOwnershipGuard())
            .Handle(new RollBackToDeploymentCommand(scenario.Placement.Id, madeById), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    // Why: named by the deployment to return to, the server assembles the rollback: the earlier build and spec version,
    // and the deployment it returns to, which policy reads as a rollback and which ends what stands as rolled back.
    [TestMethod]
    public async Task RollingBackToAnEarlierDeployment_MakesAReleaseWorkflow_OfItsBuild()
    {
        // Given
        var (scenario, earlier, _) = await SeedAsync();

        // When
        var workflowId = await RollBackToAsync(scenario, earlier.MadeBy.Id);

        // Then
        await using var reading = _database.NewContext();
        var rollback = Assert.IsInstanceOfType<ReleaseWorkflow>(
            await reading.Workflows.Include(made => made.Groups).SingleAsync(made => made.Id == workflowId));
        var group = Assert.IsInstanceOfType<ReleaseStepGroup>(rollback.InstanceStepGroups.Single());

        Assert.AreEqual(WorkflowType.Release, rollback.Type);
        Assert.AreEqual(scenario.Component.ToRef(), rollback.Subject);
        Assert.AreEqual(InstanceType.Component, group.Level);
        Assert.AreEqual(earlier.ArtifactRef, group.ArtifactRef);
        Assert.AreEqual(earlier.MadeBy, group.RollbackTo);
        Assert.IsTrue(group.IsRollback);

        var placed = await reading.GroupExecutions.SingleAsync(
            execution => execution.WorkflowId == workflowId && execution.GroupKey != InstanceWorkflow.Keys.Gate);
        Assert.IsTrue(placed.HoldsInstance);

        var placement = (await new WorkloadInstanceRepository(reading).GetAsync(scenario.Placement.Id))!;
        Assert.AreEqual(earlier.ArtifactRef, placement.Desired.ArtifactRef);
    }

    // Why: the deployment that stands has nothing to return to, and one that was rolled back would put back a state
    // somebody already took back. Both are refused in words that say which.
    [TestMethod]
    public async Task RollingBackToWhatStands_OrToWhatWasRolledBack_IsRefused()
    {
        // Given
        var (scenario, earlier, standing) = await SeedAsync();

        // When / Then
        var now = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RollBackToAsync(scenario, standing.MadeBy.Id));
        Assert.Contains("what stands now", now.Message);

        // Given: a rollback to the earlier one completed, so what stood is rolled back
        var placement = (await new WorkloadInstanceRepository(_database.Context).GetAsync(scenario.Placement.Id))!;
        placement.RecordDeployment(
            Deployed(scenario, earlier.ArtifactRef!, earlier.SpecVersionRef!, DateTimeOffset.UtcNow), rollsBack: true, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        var reversed = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RollBackToAsync(scenario, standing.MadeBy.Id));
        Assert.Contains("was rolled back", reversed.Message);
    }

    // Why: quarantine stops a build from shipping, a rollback's as much as a release's. A disclosed CVE in the build a
    // rollback returns to must not reach the slot because the person asked for a rollback rather than a release.
    [TestMethod]
    public async Task RollingBackToAQuarantinedBuild_IsRefused()
    {
        // Given
        var (scenario, earlier, _) = await SeedAsync();
        var artifact = (await new ArtifactRepository(_database.Context).GetAsync(scenario.Artifact.Id))!;
        artifact.Quarantine("CVE-2026-0002", scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When / Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RollBackToAsync(scenario, earlier.MadeBy.Id));
        Assert.Contains("CVE-2026-0002", refused.Message);
    }

    // Why: the instance lease. A rollback at an instance where other work is running would race it for the same
    // release.
    [TestMethod]
    public async Task ASecondRollback_WhileTheFirstHoldsTheInstance_IsRefused()
    {
        // Given
        var (scenario, earlier, _) = await SeedAsync();
        await RollBackToAsync(scenario, earlier.MadeBy.Id);

        // When / Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RollBackToAsync(scenario, earlier.MadeBy.Id));
        Assert.Contains("already running", refused.Message);
    }

    // Why: a deployment that ran the same build, spec version and blueprint version as what stands has nothing to return
    // to: rolled back to, it would deploy the same again and read as a rollback that put something right. The page offers
    // it only where the command would take it.
    [TestMethod]
    public async Task RollingBackToADeploymentOfWhatStands_IsRefused_AndNotOffered()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var specVersion = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, Guid.CreateVersion7());
        var earlier = Deployed(scenario, scenario.Artifact.ToRef(), specVersion, DateTimeOffset.UtcNow.AddHours(-2));
        var standing = Deployed(scenario, scenario.Artifact.ToRef(), specVersion, DateTimeOffset.UtcNow.AddHours(-1));
        scenario.Placement.RecordDeployment(earlier, rollsBack: false, scenario.ActorId);
        scenario.Placement.RecordDeployment(standing, rollsBack: false, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RollBackToAsync(scenario, earlier.MadeBy.Id));

        // Then
        Assert.Contains("same build, spec version and blueprint version", refused.Message);
        await using var reading = _database.NewContext();
        var read = (await new WorkloadInstanceReadStore(reading).GetByIdAsync(scenario.Placement.Id))!;
        Assert.IsFalse(read.Deployments.Single(deployment => deployment.GroupExecutionId == earlier.MadeBy.Id).CanBeReturnedTo);
    }

    // Why: what a page offers as "Roll back to this" is the server's to say, from the same rule the command checks.
    [TestMethod]
    public void OnlyAReplacedDeploymentThatRanABuild_CanBeReturnedTo()
    {
        var at = DateTimeOffset.UtcNow;
        var deployment = new Deployment(
            EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), at, EntityRef.To("blueprint-version", Guid.CreateVersion7()),
            BlueprintToolType.Helm, new HelmContext("checkout", "eu"), null,
            EntityRef.To("artifact", Guid.CreateVersion7()), null, null, null, []);

        Assert.IsFalse(deployment.CanBeReturnedTo);
        Assert.IsTrue((deployment with { Ending = DeploymentEnding.Replaced }).CanBeReturnedTo);
        Assert.IsFalse((deployment with { Ending = DeploymentEnding.RolledBack }).CanBeReturnedTo);
        Assert.IsFalse((deployment with { Ending = DeploymentEnding.Decommissioned }).CanBeReturnedTo);
        Assert.IsFalse((deployment with { Ending = DeploymentEnding.Replaced, ArtifactRef = null }).CanBeReturnedTo);
    }
}
