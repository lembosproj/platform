using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>
/// A release workflow deploys what a release ships at its instances, and a component's rollback is one (ADR012). A
/// component's release step group names its build, and a rollback's the deployment it returns to. A retry carries the
/// groups that passed. Along its version's path (ADR015), a release has a destination group per node it enters, a deploy
/// group per slot there whose placement is bound when the destination is entered, and a leaving group per environment the
/// version leaves, with a teardown group per placement after it.
/// </summary>
[TestClass]
public class ReleaseWorkflowTests
{
    // ── By hand or a rollback ──

    private static readonly EntityRef Component = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());
    private static readonly EntityRef Build = EntityRef.To(InfrastructureEntityTypes.Artifact, Guid.CreateVersion7());
    private static readonly EntityRef EarlierDeployment = EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7());

    private static ReleaseStepGroup ComponentGroup(EntityRef? artifact = null, EntityRef? rollbackTo = null, string slot = "eu", EntityRef? version = null) =>
        new(InstanceType.Component,
            EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()),
            slot,
            BlueprintToolType.Helm,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            null,
            version,
            artifactRef: artifact,
            rollbackTo: rollbackTo);

    [TestMethod]
    public void ARollback_IsAReleaseWorkflow_WithNoGate_AndOneReleaseStepGroupThatReturnsToTheDeployment()
    {
        // Given / When
        var rollback = ReleaseWorkflow.RollBack(Component, ComponentGroup(Build, EarlierDeployment), createdById: null);

        // Then
        Assert.AreEqual(WorkflowType.Release, rollback.Type);
        Assert.IsNull(rollback.FindGroup(Keys.Gate));
        var group = (ReleaseStepGroup)rollback.InstanceStepGroups.Single();
        Assert.IsTrue(group.IsRollback);
        Assert.AreEqual("Roll back in slot eu", group.Label);
        Assert.AreEqual(Build, group.ArtifactRef);
        Assert.IsEmpty(group.DependsOn);
        Assert.AreSequenceEqual(
            [
                Keys.Resolve, Keys.Init, Keys.Render, Keys.Diff,
                Keys.Policy, Keys.Upgrade, Keys.Status
            ],
            [.. group.Steps.Select(step => step.Key)]);
    }

    // Why: a redeploy is no rollback and no release along a path, and each reads differently on its page. It names the
    // version it runs, or nobody could tell later what was deployed.
    [TestMethod]
    public void ARedeploy_IsNeitherARollbackNorARelease_AndNamesItsVersion()
    {
        // Given
        var version = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, Guid.CreateVersion7());

        // When
        var redeploy = ReleaseWorkflow.Redeploy(Component, ComponentGroup(Build, version: version), createdById: null);

        // Then
        Assert.IsTrue(redeploy.Redeploys);
        Assert.IsFalse(redeploy.WalksPath);
        Assert.AreEqual(version, ((ReleaseStepGroup)redeploy.InstanceStepGroups.Single()).SpecVersionRef);
        Assert.IsFalse(ReleaseWorkflow.RollBack(Component, ComponentGroup(Build, EarlierDeployment), createdById: null).Redeploys);
        Assert.IsFalse(TwoDestinations().Redeploys);

        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => ReleaseWorkflow.Redeploy(Component, ComponentGroup(Build), createdById: null));
        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => ReleaseWorkflow.Redeploy(Component, ComponentGroup(Build, EarlierDeployment, version: version), createdById: null));
    }

    // Why: what a component deploys is a build. A component's group without one would deploy whatever its chart
    // defaults to, and a resource's with one would carry a build nothing reads.
    [TestMethod]
    public void AComponentsReleaseStepGroup_NamesItsBuild_AndNoOtherDoes()
    {
        Assert.Contains("names the build", Assert.ThrowsExactly<OrchestratorDomainException>(() => ComponentGroup()).Message);

        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ReleaseStepGroup(
            InstanceType.Resource, EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), "eu", BlueprintToolType.Terraform,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null, null, artifactRef: Build));
    }

    [TestMethod]
    public void ARollback_NamesTheDeploymentItReturnsTo()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ReleaseWorkflow.RollBack(Component, ComponentGroup(Build), null));
    }

    // Why: a component's build is deployed by a release. A provision step group at a component would apply its chart
    // with no build named.
    [TestMethod]
    public void AComponent_HasNoProvisionStepGroup()
    {
        var provision = () => new ProvisionStepGroup(
            InstanceType.Component, EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), "eu", BlueprintToolType.Helm,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null, null);

        Assert.Contains("release step group", Assert.ThrowsExactly<OrchestratorDomainException>(provision).Message);
    }

    // Why: a retry runs again only what did not pass. A group that succeeded carried as anything but passed would block
    // the groups after it, or deploy its instance a second time.
    [TestMethod]
    public void AGroupCarriedIntoARetry_HasPassed_RaisesNothing_AndHoldsNoInstance()
    {
        // Given
        var release = ReleaseWorkflow.For(Component, [ComponentGroup(Build), ComponentGroup(Build, slot: "us")], null);
        var first = release.LatestAttempt!;
        var group = release.InstanceStepGroups[0];

        // When
        var carried = GroupExecution.CarriedOver(release, first, group, passedIn: 1, createdById: null);

        // Then
        Assert.IsTrue(carried.HasPassed);
        Assert.IsTrue(carried.IsReached);
        Assert.IsFalse(carried.HoldsInstance);
        Assert.IsTrue(carried.Steps.All(step => step is { Status: StepStatus.Skipped, Reason: "Succeeded in attempt 1." }));
        Assert.IsNull(carried.DomainEvents);
    }

    // ── Along a path ──

    private static readonly EntityRef Resource = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());
    private static readonly EntityRef Staging = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
    private static readonly EntityRef Production = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
    private static readonly EntityRef SpecVersion = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, Guid.CreateVersion7());
    private static readonly EntityRef BlueprintVersion = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());
    private static readonly Guid Publisher = Guid.CreateVersion7();
    private const string Name = "checkout/orders-db-1-0-0";

    private static DestinationStepGroup Enter(string node, EntityRef environment, bool isProduction = false, params string[] after) =>
        DestinationStepGroup.Entering(node, environment, node, isProduction, after);

    private static DestinationStepGroup Exit(DestinationStepGroup entry, params string[] after) =>
        DestinationStepGroup.Exiting(entry, entry.NodeKey ?? "gone", after);

    private static ReleaseStepGroup Deploy(
        DestinationStepGroup destination, EntityRef? specVersion = null, string slot = "eu", params string[] after) =>
        ReleaseStepGroup.AtDestination(
            destination, InstanceType.Resource, slot, BlueprintToolType.Terraform, BlueprintVersion, null, specVersion ?? SpecVersion,
            after: after);

    private static TeardownStepGroup Departing(DestinationStepGroup entry, string slot = "eu", params string[] after) =>
        TeardownStepGroup.Departing(
            entry, InstanceType.Resource, APlacement(), slot, BlueprintToolType.Terraform, BlueprintVersion, null, SpecVersion,
            grace: null, snapshotBeforeDestroy: false, after);

    private static EntityRef APlacement() => EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7());

    private static readonly Guid PromotionReview = Guid.CreateVersion7();

    /// <summary>What an entry gate's policy step finds: <paramref name="verdicts"/>, asked at promotion time.</summary>
    private static EvaluatePolicyReport Promotion(params PolicyEvaluation[] verdicts) =>
        new([PolicyEvaluationPhase.OnRelease], verdicts);

    /// <summary>A passing on-release verdict that asks one person of the default scope to agree.</summary>
    private static PolicyEvaluation AsksOne() =>
        new(PromotionReview, Guid.CreateVersion7(), "lembos/promotion-review", PolicyEvaluationPhase.OnRelease,
            PolicyEnforcement.Enforce, "a second person agrees", PolicyOutcome.Pass, message: null, requiredApprovals: 1);

    /// <summary>Staging, then production after it: each environment's entry gate, its deploy and its exit gate.</summary>
    private static ReleaseWorkflow TwoDestinations()
    {
        var staging = Enter("staging", Staging);
        var stagingDeploy = Deploy(staging);
        var stagingExit = Exit(staging, stagingDeploy.Key);
        var production = Enter("production", Production, isProduction: true, after: stagingExit.Key);
        var productionDeploy = Deploy(production);

        return ReleaseWorkflow.AlongPath(
            Resource, SpecVersion,
            [staging, stagingDeploy, stagingExit, production, productionDeploy, Exit(production, productionDeploy.Key)],
            Publisher,
            Name);
    }

    // ── Laid out ──

    // Why: the entry gate's steps are the order the release meets them in. On-release policy, and the people it asks
    // to agree, come before the queue, because that policy sets the queue's discipline; placing the release first would
    // act on what nobody agreed to yet.
    [TestMethod]
    public void EnteringADestination_AsksPromotionPolicy_ThenWaitsForTheDestination()
    {
        // When
        var destination = Enter("staging", Staging);

        // Then
        Assert.AreSequenceEqual([Keys.Policy, Keys.Destination], [.. destination.Steps.Select(step => step.Key)]);
        Assert.AreEqual(WorkflowStepType.EvaluatePolicy, destination.Steps.Single(step => step.Key == Keys.Policy).Type);
        var queue = destination.Steps.Single(step => step.Key == Keys.Destination);
        Assert.AreEqual(WorkflowStepType.AwaitDestination, queue.Type);
        Assert.AreEqual("Queue", queue.Label);
        Assert.AreSequenceEqual([Keys.Policy], queue.DependsOn);
        Assert.AreEqual("enter-staging", destination.Key);
        Assert.IsFalse(destination.Leaves);
    }

    // Why: where the version no longer names placements in an environment it still runs in, they go inside it — after
    // the deploys there, so the new placements stand before the old ones go, and before the exit gate, so the next
    // environment is entered only once they are gone. Each asks decommission policy of its own destroy.
    [TestMethod]
    public void AnEnvironmentLeftInPart_TakesItsPlacementsAwayAfterItsDeploys_AndBeforeItsExit()
    {
        // Given
        var staging = Enter("staging", Staging);
        var deploy = Deploy(staging);
        var teardown = Departing(staging, "us", deploy.Key);
        var exit = Exit(staging, teardown.Key);

        // When
        var release = ReleaseWorkflow.AlongPath(Resource, SpecVersion, [staging, deploy, teardown, exit], Publisher, Name);

        // Then
        Assert.AreSequenceEqual([Keys.Policy, Keys.Destination], [.. staging.Steps.Select(step => step.Key)]);
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeTeardown],
            release.PolicyCheckpointsOf(teardown.Key, Keys.Policy));
        Assert.AreSequenceEqual([staging.Key, deploy.Key], teardown.DependsOn);
        Assert.AreEqual("staging/us/teardown", teardown.Key);
        Assert.AreSequenceEqual([deploy, teardown], release.GroupsAt(staging), SequenceOrder.InAnyOrder);
        Assert.AreSame(staging, release.DestinationOf(teardown));
    }

    // Why: leaving an environment the version no longer names asks nobody to agree on the way in: that was agreed when
    // the version was published. Its gate only waits for the destination, each teardown after it asks decommission
    // policy of its own destroy, and an exit gate closes it like any other.
    [TestMethod]
    public void AnEnvironmentLeftAltogether_OnlyWaitsForTheDestination_AndItsTeardownsAskDecommissionPolicy()
    {
        // Given
        var leaving = DestinationStepGroup.Leaving(Production, "production");
        var teardown = Departing(leaving);
        var release = ReleaseWorkflow.AlongPath(
            Resource, SpecVersion, [leaving, teardown, Exit(leaving, teardown.Key)], Publisher, Name);

        // Then
        Assert.AreSequenceEqual([Keys.Destination], [.. leaving.Steps.Select(step => step.Key)]);
        Assert.AreEqual("Queue", leaving.Steps.Single().Label);
        Assert.IsTrue(leaving.Leaves);
        Assert.IsNull(leaving.NodeKey);
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeTeardown],
            release.PolicyCheckpointsOf(teardown.Key, Keys.Policy));
        Assert.Contains(leaving.Key, release.InstanceStepGroups.Single().DependsOn);
        Assert.IsTrue(release.ExitOf(leaving)!.Leaves);
    }

    // Why: an environment's slots go in the environment's order. A slot's group follows the slots it depends on as well
    // as the entry gate, and is still read as behind that gate, where the release going in was agreed to.
    [TestMethod]
    public void ASlotsGroup_FollowsTheSlotsItDependsOn_AndStaysBehindTheEntryGate()
    {
        // Given
        var staging = Enter("staging", Staging);
        var first = Deploy(staging, slot: "a");
        var second = Deploy(staging, slot: "b");
        var third = Deploy(staging, null, "c", first.Key, second.Key);
        var exit = Exit(staging, third.Key);

        // When
        var release = ReleaseWorkflow.AlongPath(Resource, SpecVersion, [staging, first, second, third, exit], Publisher, Name);

        // Then
        Assert.AreSequenceEqual([staging.Key, "staging/a", "staging/b"], third.DependsOn);
        Assert.AreSame(staging, release.DestinationOf(third));
        Assert.HasCount(3, release.GroupsAt(staging));
    }

    // Why: the exit gate is how the next environment knows this one is done. It has one step that passes as it is
    // reached, and an entry gate and its exit gate find each other, so a release with an entry gate and no exit is
    // refused: nothing could follow it.
    [TestMethod]
    public void AnExitGate_ClosesItsEnvironment_AndEveryEntryGateHasOne()
    {
        // Given
        var staging = Enter("staging", Staging);
        var deploy = Deploy(staging);
        var exit = Exit(staging, deploy.Key);
        var release = ReleaseWorkflow.AlongPath(Resource, SpecVersion, [staging, deploy, exit], Publisher, Name);

        // Then
        Assert.AreEqual("exit-staging", exit.Key);
        Assert.IsTrue(exit.Exits);
        Assert.AreEqual(WorkflowStepType.ExitDestination, exit.Steps.Single().Type);
        Assert.AreSequenceEqual([deploy.Key], exit.DependsOn);
        Assert.AreSame(exit, release.ExitOf(staging));
        Assert.AreSame(staging, release.EntryOf(exit));
        Assert.AreSequenceEqual([staging], release.EntryGates);
        Assert.AreSequenceEqual([staging.Key], Exit(staging).DependsOn);
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            ReleaseWorkflow.AlongPath(Resource, SpecVersion, [staging, deploy], Publisher, Name));
    }

    // Why: each policy step asks at its own checkpoints. An entry gate asked at before-deploy would judge a plan that does
    // not exist yet, and a deploy group asked only at plan time would let a before-deploy rule through.
    [TestMethod]
    public void AnEntryGatesPolicyStep_AsksOnRelease_AndADeployGroupsAsksOnPlanAndBeforeDeploy()
    {
        // Given
        var release = TwoDestinations();

        // Then
        Assert.AreSequenceEqual([PolicyEvaluationPhase.OnRelease], release.PolicyCheckpointsOf("enter-staging", Keys.Policy));
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
            release.PolicyCheckpointsOf(ReleaseStepGroup.KeyAt("staging", "eu"), Keys.Policy));
        Assert.IsEmpty(release.PolicyCheckpointsOf("enter-staging", Keys.Destination));
        Assert.IsEmpty(release.PolicyCheckpointsOf("exit-staging", Keys.Exit));
        Assert.IsTrue(release.WalksPath);
    }

    // Why: a release along a path is its destinations, deploys and departures. A queue gate, a check or a deploy of
    // another version would act outside the path the version was published with.
    [TestMethod]
    public void ARelease_AlongAPath_RefusesWhatIsNoPartOfThePath()
    {
        // Given
        var staging = Enter("staging", Staging);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ReleaseWorkflow.AlongPath(Resource, SpecVersion, [], Publisher, Name));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ReleaseWorkflow.AlongPath(
            Resource, SpecVersion,
            [staging, Deploy(staging, EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, Guid.CreateVersion7())), Exit(staging)],
            Publisher,
            Name));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ReleaseStepGroup.AtDestination(
            DestinationStepGroup.Leaving(Staging, "staging"), InstanceType.Resource, "eu", BlueprintToolType.Terraform,
            BlueprintVersion, null, SpecVersion));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ReleaseStepGroup.AtDestination(
            Exit(staging), InstanceType.Resource, "eu", BlueprintToolType.Terraform, BlueprintVersion, null, SpecVersion));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Departing(Exit(staging)));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Exit(Exit(staging)));
    }

    // ── Placed on entry ──

    // Why: a deploy group has no placement until its destination is entered, and the placement it is bound to then is
    // the one its work holds. Binding it to a second one would move the work to another instance mid-release.
    [TestMethod]
    public void ADeployGroup_IsBoundOnce_ToThePlacementMadeOnEntry()
    {
        // Given
        var release = TwoDestinations();
        var key = ReleaseStepGroup.KeyAt("staging", "eu");
        var placement = APlacement();

        // When
        var before = release.InstanceStepGroupOf(key)!.InstanceRef;
        release.Place(key, placement, Publisher);
        release.Place(key, placement, Publisher);

        // Then
        Assert.IsNull(before);
        Assert.AreEqual(placement, release.InstanceStepGroupOf(key)!.InstanceRef);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => release.Place(key, APlacement(), Publisher));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => release.Place("enter-staging", APlacement(), Publisher));
    }

    // Why: a group execution takes its instance when it is reached; one reached before its group was bound would hold
    // nothing, and two releases could deploy to the same placement at once.
    [TestMethod]
    public void ADeployGroupReached_AfterItWasBound_HoldsThePlacement()
    {
        // Given
        var release = TwoDestinations();
        var key = ReleaseStepGroup.KeyAt("staging", "eu");
        var execution = new GroupExecution(release, release.LatestAttempt!, release.FindGroup(key)!, Publisher);
        var placement = APlacement();
        release.Place(key, placement, Publisher);

        // When
        execution.Reach(Publisher, release.InstanceStepGroupOf(key)!.InstanceRef!.Id);

        // Then
        Assert.IsTrue(execution.HoldsInstance);
        Assert.AreEqual(placement.Id, execution.InstanceId);
    }

    // ── Agreed on the way in ──

    // Why: the release is placed in the environment only once the people promotion policy asks have agreed. Placed
    // before then, it would deploy what nobody agreed to.
    [TestMethod]
    public void AnEntryGate_WaitsForTheDestination_OnlyOnceItsPeopleHaveAgreed()
    {
        // Given
        var release = TwoDestinations();
        var execution = new GroupExecution(release, release.LatestAttempt!, release.FindGroup("enter-staging")!, Publisher);
        execution.AskApprovals(Keys.Policy, Promotion(AsksOne()), null);
        var queued = () => execution.WaitStep(Keys.Destination, "Waits behind the release of version 0.9.0.", null);

        // When
        var early = Assert.ThrowsExactly<OrchestratorDomainException>(queued);
        execution.Approve(Keys.Policy, PromotionReview, Guid.CreateVersion7(), null, OwnerStanding.GroupAbove, Publisher);
        queued();

        // Then
        Assert.Contains("follows 'policy'", early.Message);
        Assert.AreEqual(StepStatus.Succeeded, execution.FindStep(Keys.Policy)!.Status);
        Assert.AreEqual(StepStatus.Waiting, execution.FindStep(Keys.Destination)!.Status);
        Assert.AreEqual(nameof(StepGroupType.Destination), execution.DomainEvents!.OfType<ApprovalAskedDomainEvent>().Single().GroupType);
        Assert.AreEqual(nameof(StepGroupType.Destination), execution.DomainEvents!.OfType<StepApprovedDomainEvent>().Single().GroupType);
    }

    // Why: an entry gate's approval is people agreeing to a release going in, not a plan. Said as a plan's, a reader of
    // the release looks for a plan that is not there.
    [TestMethod]
    public void AnEntryGateRejected_SaysTheReleaseGoingInWasRejected()
    {
        // Given
        var release = TwoDestinations();
        var execution = new GroupExecution(release, release.LatestAttempt!, release.FindGroup("enter-staging")!, Publisher);
        execution.AskApprovals(Keys.Policy, Promotion(AsksOne()), null);

        // When
        execution.Reject(
            Keys.Policy, PromotionReview, Guid.CreateVersion7(), OwnerStanding.OwningGroup, Publisher,
            "Staging is being rebuilt this week.");

        // Then
        Assert.AreEqual(StepStatus.Rejected, execution.FindStep(Keys.Policy)!.Status);
        var destination = execution.FindStep(Keys.Destination)!;
        Assert.AreEqual(StepStatus.Cancelled, destination.Status);
        Assert.AreEqual("Not reached: the release going in was rejected.", destination.Reason);
        Assert.AreEqual(StepStatus.Rejected, execution.Status);
    }

    // ── Waiting for a dependency ──

    private static (GroupExecution Execution, EntityRef Dependency) AtTheDestination()
    {
        var release = TwoDestinations();
        var execution = new GroupExecution(release, release.LatestAttempt!, release.FindGroup("enter-staging")!, Publisher);
        execution.AskApprovals(Keys.Policy, Promotion(), null);

        return (execution, EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()));
    }

    // Why: a destination waiting for something nothing builds waits until a person acts, so its owners are told — once,
    // not on every pass that finds the same.
    [TestMethod]
    public void ADestinationWaitingForADependencyNothingBuilds_TellsItsOwnersOnce_AndRecordsWhatItWaitsFor()
    {
        // Given
        var (execution, dependency) = AtTheDestination();
        const string reason = "Waits for orders-db to be built in slot 'eu' of staging: nothing has built it there yet.";

        // When
        execution.WaitForDependency(Keys.Destination, reason, dependency, "orders-db", nothingBuilds: true, Publisher);
        execution.WaitForDependency(Keys.Destination, reason, dependency, "orders-db", nothingBuilds: true, Publisher);

        // Then
        Assert.AreEqual(StepStatus.Waiting, execution.FindStep(Keys.Destination)!.Status);
        Assert.AreEqual(reason, execution.FindStep(Keys.Destination)!.Reason);
        Assert.AreEqual(dependency, execution.AwaitsDependency);
        var told = execution.DomainEvents!.OfType<DestinationAwaitsDependencyDomainEvent>().Single();
        Assert.AreEqual(dependency.Id, told.DependencyId);
        Assert.AreEqual("orders-db", told.DependencyName);
    }

    // Why: work already building the dependency ends the wait on its own, so nobody is told.
    [TestMethod]
    public void ADestinationWaitingForADependencyBeingBuilt_TellsNobody()
    {
        // Given
        var (execution, dependency) = AtTheDestination();

        // When
        execution.WaitForDependency(
            Keys.Destination, "Waits for orders-db to be built in slot 'eu' of staging: its release has not finished there.",
            dependency, "orders-db", nothingBuilds: false, Publisher);

        // Then
        Assert.AreEqual(dependency, execution.AwaitsDependency);
        Assert.IsEmpty(execution.DomainEvents!.OfType<DestinationAwaitsDependencyDomainEvent>());
    }

    // Why: what a destination waits for is how the end of the dependency's work finds it. Left set once it waits for
    // something else, the dependency's work would pass a release that waits for a freeze to be lifted.
    [TestMethod]
    public void ADestinationThatWaitsForSomethingElse_NoLongerWaitsForTheDependency()
    {
        // Given
        var (execution, dependency) = AtTheDestination();
        execution.WaitForDependency(Keys.Destination, "Waits for orders-db.", dependency, "orders-db", nothingBuilds: false, Publisher);

        // When
        execution.WaitStep(Keys.Destination, "staging is frozen.", Publisher);

        // Then
        Assert.IsNull(execution.AwaitsDependency);
    }

    // Why: only a release's destination reads what its version depends on; a deploy group waiting for one would never be
    // passed by the dependency's work.
    [TestMethod]
    public void AGroupThatIsNoDestination_WaitsForNoDependency()
    {
        // Given
        var release = TwoDestinations();
        var key = ReleaseStepGroup.KeyAt("staging", "eu");
        var execution = new GroupExecution(release, release.LatestAttempt!, release.FindGroup(key)!, Publisher);

        // When
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(() => execution.WaitForDependency(
            execution.Steps.First().StepKey, "Waits.", EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()),
            "orders-db", nothingBuilds: true, Publisher));

        // Then
        Assert.Contains("not a release's destination", refused.Message);
    }

    // ── Endings ──

    // Why: a newer release took the destination. The older one's steps end superseded, saying why, and the event settles
    // the approval its people were asked for, which nothing would answer otherwise.
    [TestMethod]
    public void ADestinationSuperseded_EndsItsOpenSteps_AndSaysSo()
    {
        // Given
        var release = TwoDestinations();
        var execution = new GroupExecution(release, release.LatestAttempt!, release.FindGroup("enter-staging")!, Publisher);
        execution.AskApprovals(Keys.Policy, Promotion(AsksOne()), null);

        // When
        execution.Supersede("Superseded by the newer release of version 1.1.0.", null);
        execution.Supersede("Asked again.", null);

        // Then
        var policy = execution.FindStep(Keys.Policy)!;
        Assert.AreEqual(StepStatus.Superseded, policy.Status);
        Assert.AreEqual("Superseded by the newer release of version 1.1.0.", policy.Reason);
        Assert.AreEqual(StepStatus.Superseded, execution.FindStep(Keys.Destination)!.Status);
        Assert.AreEqual(StepStatus.Superseded, execution.Status);
        Assert.HasCount(1, execution.DomainEvents!.OfType<GroupExecutionSupersededDomainEvent>());
    }

    // Why: a release superseded is replaced, not broken. Retrying it would walk an older version past the newer one.
    [TestMethod]
    public void AnAttemptSuperseded_CannotBeRetried()
    {
        // Given
        var release = TwoDestinations();
        release.EndAttempt(1, AttemptStatus.Superseded, "A newer release took over enter-staging.", null);

        // When
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(() => release.Retry(Publisher));

        // Then
        StringAssert.Contains(refused.Message, "newer release");
    }

    // Why: reaching production is what a release is judged by, and it happens once. A second event would announce a
    // second arrival that never happened.
    [TestMethod]
    public void ReachingProduction_IsRecordedOnce()
    {
        // Given
        var release = TwoDestinations();

        // When
        release.MarkReachedProduction(null);
        var first = release.ReachedProductionAt;
        release.MarkReachedProduction(null);

        // Then
        Assert.IsNotNull(first);
        Assert.AreEqual(first, release.ReachedProductionAt);
        Assert.HasCount(1, release.DomainEvents!.OfType<ReleaseReachedProductionDomainEvent>());
    }

    // ── A component's build ──

    // Why: a component's release ships one build. One with no build, or with a deploy group carrying another, would put
    // in a slot what nobody released.
    [TestMethod]
    public void AComponentsRelease_ShipsOneBuild_AndEveryDeployGroupDeploysIt()
    {
        // Given
        var component = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());
        var build = EntityRef.To(InfrastructureEntityTypes.Artifact, Guid.CreateVersion7());
        var other = EntityRef.To(InfrastructureEntityTypes.Artifact, Guid.CreateVersion7());
        var staging = Enter("staging", Staging);

        ReleaseStepGroup DeployOf(EntityRef? artifact) => ReleaseStepGroup.AtDestination(
            staging, InstanceType.Component, "eu", BlueprintToolType.Helm, BlueprintVersion, null, SpecVersion, artifact);

        // When
        var release = ReleaseWorkflow.AlongPath(component, SpecVersion, [staging, DeployOf(build), Exit(staging)], Publisher, Name, build);

        // Then
        Assert.AreEqual(build, release.ArtifactRef);
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            ReleaseWorkflow.AlongPath(component, SpecVersion, [staging, DeployOf(null), Exit(staging)], Publisher, Name));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            ReleaseWorkflow.AlongPath(component, SpecVersion, [staging, DeployOf(other), Exit(staging)], Publisher, Name, build));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            ReleaseWorkflow.AlongPath(Resource, SpecVersion, [staging, Deploy(staging), Exit(staging)], Publisher, Name, build));
    }

    // ── Abandoning it ──

    // Why: abandoning says why, and only while the release runs; a release that ended has nothing left to stop.
    [TestMethod]
    public void AbandoningARelease_SaysWhy_AndOnlyWhileItRuns()
    {
        // Given
        var running = TwoDestinations();
        var ended = TwoDestinations();
        ended.EndAttempt(1, AttemptStatus.Failed, null, null);

        // When
        running.Abandon("Wrong version.", Publisher);

        // Then
        Assert.HasCount(1, running.DomainEvents!.OfType<ReleaseWorkflowAbandonedDomainEvent>());
        Assert.ThrowsExactly<OrchestratorDomainException>(() => TwoDestinations().Abandon(" ", Publisher));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ended.Abandon("Too late.", Publisher));
    }

    // Why: an abandoned release ends cancelled, which a retry would otherwise take up again, walking on as if nobody had
    // given it up. It records who gave it up and why, so it reads as abandoned rather than as a cancel.
    [TestMethod]
    public void AnAbandonedRelease_RecordsWhoAndWhy_AndIsNeverRetried()
    {
        // Given
        var release = TwoDestinations();

        // When
        release.Abandon(" Wrong version. ", Publisher);
        release.EndAttempt(1, AttemptStatus.Cancelled, "Wrong version.", Publisher);

        // Then
        Assert.IsNotNull(release.AbandonedAt);
        Assert.AreEqual(Publisher, release.AbandonedById);
        Assert.AreEqual("Wrong version.", release.AbandonReason);
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(() => release.Retry(Publisher));
        Assert.Contains("was abandoned: Wrong version.", refusal.Message);
    }
}
