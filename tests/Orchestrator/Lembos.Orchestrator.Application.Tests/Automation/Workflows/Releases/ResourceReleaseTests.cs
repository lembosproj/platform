using System.Reflection;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows.Releases;

/// <summary>
/// A published resource version is released by one workflow along its path (ADR015): a destination group per node,
/// which asks promotion-time policy, waits for the people it names and for the destination, places the resource there
/// and asks pre-deploy policy, and a deploy group per slot behind it.
/// </summary>
/// <remarks>Each request is committed on its own, as the pipeline commits it.</remarks>
[TestClass]
public class ResourceReleaseTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();


    private static ReleaseResourceVersionCommandHandler Maker(OrchestratorDbContext context) =>
        WorkflowFixtures.ResourceReleaseMaker(context);

    private static PassReleaseDestinationsCommandHandler Passer(OrchestratorDbContext context) =>
        WorkflowFixtures.ReleaseDestinationsPasser(context);

    // The commands ask for the approve permission, so holding it is what reaching the handler means. Who of its holders
    // may agree is the handler's to read, from the groups they are in.
    private static DecideDestinationCommandHandler Decider(OrchestratorDbContext context, Guid deciderId) =>
        new(new GroupExecutionRepository(context),
            new WorkflowRepository(context),
            DeliveryScenario.Subjects(context),
            new ReleaseHoldCheck(new InstanceSpecRepository(context), new EnvironmentRepository(context)),
            DeliveryScenario.Approvers(context),
            new TestOwnershipGuard(),
            new TestPrincipal(deciderId));

    private static DecideDestinationCommand Approving(Guid gateId, Guid policyId) =>
        new(gateId, [new PolicyDecisionInput(policyId, "Approve")]);

    private static DecideDestinationCommand Rejecting(Guid gateId, Guid policyId, string reason) =>
        new(gateId, [new PolicyDecisionInput(policyId, "Reject")], Reason: reason);

    /// <summary>The scenario, with a rule admitting the resource everywhere and a spec for it that names nowhere yet.</summary>
    private async Task<(DeliveryScenario Scenario, InstanceSpec Spec)> SeedAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // The triggers act as the platform, which places what they enter as its author.
        _database.Context.Principals.Add(ServiceAccount.CreatePlatform(PlatformPrincipal.Id, PlatformPrincipal.Name));
        _database.Context.PlacementRules.Add(TestData.PlacementRule(
            scenario.OwnerId, scenario.ActorId, "floor", environment: EnvironmentSelector.Any));

        var spec = new InstanceSpec(
            InstanceSpecType.Resource, scenario.Resource.ToRef(), scenario.OwnerId, scenario.ActorId);

        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        return (scenario, spec);
    }

    /// <summary>
    /// Publishes a version of the spec placing the resource in the default slot of <paramref name="environment"/>, or of
    /// the scenario's environment.
    /// </summary>
    private async Task<Guid> PublishAsync(
        DeliveryScenario scenario, string tag, DeliveryEnvironment? environment = null, RetentionPolicy? retention = null)
    {
        await using var writing = _database.NewContext();

        var spec = (await new InstanceSpecRepository(writing).GetBySubjectIdAsync(scenario.Resource.Id))!;
        var version = spec.PublishNewVersion(
            tag, scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of(new PlacementIntentEntry((environment ?? scenario.Environment).ToRef(), [scenario.SlotName])),
            retention: retention);

        await writing.SaveChangesAsync();
        return version.Id;
    }

    /// <summary>
    /// The resource standing in the scenario's slot, placed by version 1.0.0 with <paramref name="retention"/>, and a
    /// second environment with a slot the next version moves it to.
    /// </summary>
    private async Task<(Guid PlacementId, DeliveryEnvironment Staging)> StandingAsync(DeliveryScenario scenario, RetentionPolicy? retention)
    {
        var placedBy = await PublishAsync(scenario, "1.0.0", retention: retention);

        var placement = WorkloadInstance.For(
            InstanceType.Resource, scenario.Resource.ToRef(), scenario.Environment.ToRef(),
            scenario.SlotInstance.Id, scenario.SlotName,
            new DesiredState(scenario.BlueprintVersionRef(), null, EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, placedBy), null, null),
            scenario.OwnerId, scenario.ActorId);
        _database.Context.WorkloadInstances.Add(placement);

        await _database.Context.SaveChangesAsync();
        return (placement.Id, await EnvironmentAsync(scenario, "staging"));
    }

    /// <summary>
    /// An environment of <paramref name="stage"/> attached to the scenario's target, with <paramref name="slots"/> — or
    /// the default slot — each built and standing, or, where it is not <paramref name="built"/>, declared and waiting to be
    /// built.
    /// </summary>
    private async Task<DeliveryEnvironment> EnvironmentAsync(
        DeliveryScenario scenario, string name, EnvironmentStage? stage = null, bool built = true, params SlotDefinition[] slots)
    {
        var environment = new DeliveryEnvironment(
            QualifiedName.Default(name), EnvironmentType.Shared, stage ?? EnvironmentStage.Staging, scenario.OwnerId, null, scenario.ActorId);
        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false, slots.Length == 0 ? null : slots, null, null,
            "seeded", scenario.ActorId);
        _database.Context.Environments.Add(environment);

        foreach (var declared in version.Slots)
        {
            var desired = EnvironmentDesiredState.For(version, declared);
            var slot = new SlotInstance(environment.ToRef(), declared.Name, desired, scenario.OwnerId, scenario.ActorId);
            slot.BindTargets(Hosting.On(scenario.ExecutionTarget.ToRef()), scenario.ActorId);

            if (built)
            {
                slot.RecordObservedState(
                    new EnvironmentObservedState(
                        desired.EnvironmentVersionRef, desired.Signature, desired.BlueprintVersionRef, null, HealthStatus.Healthy, "seeded"),
                    DateTimeOffset.UtcNow, scenario.ActorId);
            }

            _database.Context.SlotInstances.Add(slot);
        }

        await _database.Context.SaveChangesAsync();
        return environment;
    }

    /// <summary>Publishes a version of the spec placing the resource in each of <paramref name="places"/>.</summary>
    private async Task<Guid> PublishToAsync(
        DeliveryScenario scenario, string tag, RetentionPolicy? retention, params (DeliveryEnvironment Environment, string[] Slots)[] places)
    {
        await using var writing = _database.NewContext();

        var spec = (await new InstanceSpecRepository(writing).GetBySubjectIdAsync(scenario.Resource.Id))!;
        var version = spec.PublishNewVersion(
            tag, scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of([.. places.Select(place => new PlacementIntentEntry(place.Environment.ToRef(), place.Slots))]),
            retention: retention);

        await writing.SaveChangesAsync();
        return version.Id;
    }

    /// <summary>Runs a deploy group's steps as the worker would, to the end, without anything published.</summary>
    private async Task DeployedAsync(Guid workflowId, string key)
    {
        var executionId = (await GroupAsync(workflowId, key)).Id;

        await using var writing = _database.NewContext();

        var workflow = (InstanceWorkflow)(await new WorkflowRepository(writing).GetAsync(workflowId))!;
        var group = workflow.InstanceStepGroupOf(key)!;
        var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

        execution.CompleteStep(Keys.Resolve, new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), $"{key}-state")), null);
        execution.CompleteStep(Keys.Init, new InitReport(), null);
        execution.CompleteStep(group.PlanningStep, new PlanReport(true, 1, 0, 0), null);
        execution.CompletePolicyStep(
            Keys.Policy, new EvaluatePolicyReport([PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.PreDeploy], []), null);
        execution.CompleteStep(group.ChangingStep, new ApplyReport(), null);
        execution.CompleteStep(group.ReadingStep, new ReadOutputsReport([], []), null);

        await writing.SaveChangesAsync();
    }

    private async Task<Guid> ReleaseAsync(DeliveryScenario scenario, Guid versionId)
    {
        await using var writing = _database.NewContext();

        var id = await Maker(writing).Handle(
            new ReleaseResourceVersionCommand(scenario.Resource.Id, versionId), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    private async Task PassAsync(DeliveryScenario scenario)
    {
        await using var writing = _database.NewContext();

        await Passer(writing).Handle(new PassReleaseDestinationsCommand(CatalogEntityTypes.Resource, scenario.Resource.Id), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task<GroupExecution> GroupAsync(Guid workflowId, string key) =>
        await VersionProvisions.GroupAsync(_database, workflowId, key);

    private static string Entering(DeliveryScenario scenario) =>
        DestinationStepGroup.EnteringKeyOf(IntentReleasePath.KeyOf(scenario.Environment));

    private static string Deploying(DeliveryScenario scenario) =>
        ReleaseStepGroup.KeyAt(IntentReleasePath.KeyOf(scenario.Environment), scenario.SlotName);

    // ── Made at publish ──

    // Why: the trigger that makes the release can be delivered twice. A second workflow for the same version would walk
    // the same path twice and place the resource twice.
    [TestMethod]
    public async Task PublishingAVersionThatWalksAPath_MakesOneRelease_WhoseDeployGroupHasNoInstanceYet()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var versionId = await PublishAsync(scenario, "1.0.0");

        // When
        var first = await ReleaseAsync(scenario, versionId);
        var again = await ReleaseAsync(scenario, versionId);

        // Then
        Assert.AreEqual(first, again);

        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(first))!;

        Assert.IsTrue(release.WalksPath);
        Assert.AreEqual(versionId, release.SpecVersionRef!.Id);
        var entry = release.EntryGates.Single();
        Assert.AreEqual(Entering(scenario), entry.Key);
        var deploy = release.InstanceStepGroups.OfType<ReleaseStepGroup>().Single();
        Assert.AreEqual(Deploying(scenario), deploy.Key);
        Assert.AreSequenceEqual([deploy.Key], release.ExitOf(entry)!.DependsOn);
        Assert.IsNull(deploy.InstanceRef);
        Assert.IsFalse(await reading.WorkloadInstances.AnyAsync(
            instance => instance.SubjectRef == EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id)));
    }

    // ── Entering a destination ──

    // Why: placed on entry. A placement made at publish would show the resource in an environment the release has not
    // reached, and hold a slot nothing agreed to yet.
    [TestMethod]
    public async Task ADestinationNobodyIsAskedToAgreeTo_IsEnteredAtOnce_AndItsDeployGroupIsBoundToTheNewPlacement()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.0.0"));

        // When
        await PassAsync(scenario);

        // Then
        var destination = await GroupAsync(id, Entering(scenario));
        Assert.AreEqual(StepStatus.Inactive, destination.FindStep(Keys.Policy)!.Status, "No policy applies.");
        Assert.AreEqual(GroupExecution.NoPolicyApplies, destination.FindStep(Keys.Policy)!.Reason);
        Assert.AreEqual(StepStatus.Succeeded, destination.FindStep(Keys.Destination)!.Status);

        await using var reading = _database.NewContext();
        var placement = await reading.WorkloadInstances.SingleAsync(
            instance => instance.SubjectRef == EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id));
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        var deploy = await GroupAsync(id, Deploying(scenario));

        Assert.AreEqual(placement.ToRef(), release.InstanceStepGroupOf(Deploying(scenario))!.InstanceRef);
        Assert.IsTrue(deploy.IsReached);
        Assert.IsTrue(deploy.HoldsInstance);
        Assert.AreEqual(placement.Id, deploy.InstanceId);
    }

    // Why: whoever published the version must not agree to it going anywhere; the destination waits for somebody else,
    // and nothing is placed until they agree.
    [TestMethod]
    public async Task ADestinationPolicyAsksPeopleToAgreeTo_WaitsForThem_AndThePublisherCannotAgree()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var policyId = await scenario.SeedPromotionApprovalAsync(_database);
        var approverId = await DeliveryScenario.SeedApproverAsync(_database.Context, scenario.OwnerId);
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.0.0"));
        await PassAsync(scenario);
        var gate = await GroupAsync(id, Entering(scenario));

        // When
        await using (var writing = _database.NewContext())
        {
            await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => Decider(writing, scenario.ActorId)
                .Handle(Approving(gate.Id, policyId), CancellationToken.None).AsTask());
        }

        var waiting = await GroupAsync(id, Entering(scenario));

        await using (var writing = _database.NewContext())
        {
            await Decider(writing, approverId).Handle(Approving(gate.Id, policyId), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        await PassAsync(scenario);

        // Then
        var policy = waiting.FindStep(Keys.Policy)!;
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.AreSequenceEqual([PolicyEvaluationPhase.PromotionTime], report.Checkpoints);
        Assert.IsNotNull(report.Approvals);
        Assert.AreEqual(StepStatus.Pending, waiting.FindStep(Keys.Destination)!.Status);
        Assert.AreEqual(StepStatus.Succeeded, (await GroupAsync(id, Entering(scenario))).FindStep(Keys.Policy)!.Status);
        Assert.IsTrue((await GroupAsync(id, Deploying(scenario))).IsReached);
    }

    // Why: a no at a destination is said for one policy, and the release goes no further there. Kept without the policy,
    // a reader could not tell which rule's people said no.
    [TestMethod]
    public async Task ADestinationRejectedForItsPolicy_GoesNoFurther_AndKeepsWhichPolicyItWasFor()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var policyId = await scenario.SeedPromotionApprovalAsync(_database);
        var approverId = await DeliveryScenario.SeedApproverAsync(_database.Context, scenario.OwnerId);
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.0.0"));
        await PassAsync(scenario);
        var gate = await GroupAsync(id, Entering(scenario));

        // When
        await using (var writing = _database.NewContext())
        {
            await Decider(writing, approverId).Handle(Rejecting(gate.Id, policyId, "Not this week."), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        await PassAsync(scenario);

        // Then
        var rejected = await GroupAsync(id, Entering(scenario));
        var policy = rejected.FindStep(Keys.Policy)!;
        Assert.AreEqual(StepStatus.Rejected, policy.Status);
        var approvals = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals!;
        Assert.AreEqual((policyId, approverId, "Not this week."), (approvals.RejectedFor, approvals.RejectedById, approvals.RejectedBecause));
        Assert.AreEqual(StepStatus.Cancelled, rejected.FindStep(Keys.Destination)!.Status);
        Assert.IsFalse((await GroupAsync(id, Deploying(scenario))).IsReached);
    }

    // Why: agreeing to a release going in takes the approve permission a plan's approval takes. Asked for the promote
    // permission, it would be offered to a Contributor, who makes releases, and refused to a Maintainer, who approves.
    [TestMethod]
    public async Task ADestinationsApproval_AsksTheApprovePermission_AndIsNotOfferedForThePromotePermission()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        await scenario.SeedPromotionApprovalAsync(_database);
        var approverId = await DeliveryScenario.SeedApproverAsync(_database.Context, scenario.OwnerId);
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.0.0"));
        await PassAsync(scenario);

        // When
        var approving = PolicyStepOf(
            await ReadAsync(id, new TestPrincipal(approverId) { Permissions = [Permission.AutomationWorkflowsApprove] }), Entering(scenario));
        var promoting = PolicyStepOf(
            await ReadAsync(id, new TestPrincipal(approverId) { Permissions = [Permission.DeliveryReleasesPromote] }), Entering(scenario));

        // Then
        Assert.AreEqual((true, true), (approving.CanApprove, approving.CanReject));
        Assert.AreEqual((false, false), (promoting.CanApprove, promoting.CanReject));
        Assert.Contains(PermissionNames.AutomationWorkflowsApprove, OwedRowOf(promoting).CannotApproveBecause!);
        Assert.IsNull(OwedRowOf(approving).CannotApproveBecause);
        Assert.AreEqual(
            PermissionNames.AutomationWorkflowsApprove,
            typeof(DecideDestinationCommand).GetCustomAttribute<RequiresPermissionAttribute>()!.Permission);
    }

    private static ApprovalOwedDto OwedRowOf(StepExecutionDto step) =>
        ((EvaluatePolicyReportDto)step.Report!).Approvals!.Owed.Single();

    private static StepExecutionDto PolicyStepOf(WorkflowDto read, string groupKey) =>
        read.Executions.Single(execution => execution.GroupKey == groupKey).Steps.Single(step => step.StepKey == Keys.Policy);

    // Why: a frozen environment takes no releases. The release waits at the destination, saying why, rather than
    // failing or deploying into the freeze.
    [TestMethod]
    public async Task AFrozenEnvironment_HoldsTheDestination_UntilTheFreezeIsLifted()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        await FreezeAsync(scenario, frozen: true);
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.0.0"));

        // When
        await PassAsync(scenario);
        var held = await GroupAsync(id, Entering(scenario));
        await FreezeAsync(scenario, frozen: false);
        await PassAsync(scenario);

        // Then
        Assert.AreEqual(StepStatus.Waiting, held.FindStep(Keys.Destination)!.Status);
        Assert.IsNotNull(held.FindStep(Keys.Destination)!.Reason);
        Assert.IsTrue((await GroupAsync(id, Deploying(scenario))).IsReached);
    }

    // Why: newest wins. Two versions waiting for one destination would deploy the older one and then replace it at
    // once; the older is superseded instead, says by what, and cannot be retried.
    [TestMethod]
    public async Task ANewerReleaseWaitingAtTheSameDestination_SupersedesTheOlder()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        await FreezeAsync(scenario, frozen: true);
        var older = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.0.0"));
        await PassAsync(scenario);
        var newer = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.1.0"));
        await PassAsync(scenario);

        // When
        await FreezeAsync(scenario, frozen: false);
        await PassAsync(scenario);
        await VersionProvisions.AdvanceAsync(_database, older);

        // Then
        var superseded = await GroupAsync(older, Entering(scenario));
        Assert.AreEqual(StepStatus.Superseded, superseded.Status);
        StringAssert.Contains(superseded.FindStep(Keys.Destination)!.Reason, "1.1.0");
        Assert.IsTrue((await GroupAsync(newer, Deploying(scenario))).IsReached);

        await using var reading = _database.NewContext();
        var workflow = (await new WorkflowRepository(reading).GetAsync(older))!;
        Assert.AreEqual(AttemptStatus.Superseded, workflow.LatestAttempt!.Status);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => workflow.Retry(scenario.ActorId));
    }

    // ── By environment ──

    // Why: an environment is done only when its exit gate passes, and the environment after it is entered from that gate.
    // Entering production while staging still deploys would put the change there before anything met it.
    [TestMethod]
    public async Task TheNextEnvironment_IsEnteredOnceTheExitGateOfTheOneBefore_HasPassed()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var staging = await EnvironmentAsync(scenario, "staging");
        var id = await ReleaseAsync(
            scenario,
            await PublishToAsync(scenario, "1.0.0", null, (staging, [scenario.SlotName]), (scenario.Environment, [scenario.SlotName])));
        var stagingKey = IntentReleasePath.KeyOf(staging);

        await PassAsync(scenario);
        Assert.IsFalse((await GroupAsync(id, DestinationStepGroup.EnteringKeyOf(IntentReleasePath.KeyOf(scenario.Environment)))).IsReached);

        // When
        await DeployedAsync(id, ReleaseStepGroup.KeyAt(stagingKey, scenario.SlotName));
        await PassAsync(scenario);

        // Then
        var exit = await GroupAsync(id, $"exit-{stagingKey}");
        Assert.AreEqual(StepStatus.Succeeded, exit.Status);
        Assert.AreEqual(new ExitDestinationReport(Deployed: 1, TakenAway: 0), exit.FindStep(Keys.Exit)!.Report);
        Assert.IsTrue((await GroupAsync(id, Entering(scenario))).IsReached);
    }

    // Why: a release is drawn as a box per stage holding its environments, each opening with its entry gate and closing
    // with its exit gate. Laid out by each page instead, two pages would draw the same release two ways.
    [TestMethod]
    public async Task AReleaseAcrossTwoEnvironments_IsDrawnAsABoxPerStage_EachHoldingItsEnvironmentBetweenItsGates()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var staging = await EnvironmentAsync(scenario, "staging");
        var id = await ReleaseAsync(
            scenario,
            await PublishToAsync(scenario, "1.0.0", null, (staging, [scenario.SlotName]), (scenario.Environment, [scenario.SlotName])));
        var stagingKey = IntentReleasePath.KeyOf(staging);

        // When
        var graph = (await ReadAsync(id)).Graph;

        // Then
        var stage = graph.Boxes.Single(box => box.ParentKey is null && box.Title == EnvironmentStage.Staging.Value);
        var box = graph.Boxes.Single(each => each.Title == staging.Name.ToString());
        Assert.AreEqual(stage.Key, box.ParentKey);
        var entry = graph.Nodes.Single(node => node.Key == DestinationStepGroup.EnteringKeyOf(stagingKey));
        var exit = graph.Nodes.Single(node => node.Key == $"exit-{stagingKey}");
        var deploy = graph.Nodes.Single(node => node.Key == ReleaseStepGroup.KeyAt(stagingKey, scenario.SlotName));
        Assert.AreEqual(("Entry", box.Key), (entry.Label, entry.BoxKey));
        Assert.AreEqual(("Exit", box.Key), (exit.Label, exit.BoxKey));
        Assert.AreEqual((scenario.SlotName, box.Key), (deploy.Label, deploy.BoxKey));
        Assert.Contains(new WorkflowGraphEdgeDto(WorkflowDetailReader.StartNode, entry.Key), graph.Edges);
        Assert.Contains(new WorkflowGraphEdgeDto(exit.Key, Entering(scenario)), graph.Edges);
    }

    // Why: an environment's Activity is its own work. A resource's releases change far more often than an environment
    // does, and listed there they buried its own history; they are the resource's to list.
    [TestMethod]
    public async Task AResourcesRelease_IsListedOnTheResource_AndNotOnTheEnvironmentsItGoesInto()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var staging = await EnvironmentAsync(scenario, "staging");
        var id = await ReleaseAsync(
            scenario,
            await PublishToAsync(scenario, "1.0.0", null, (staging, [scenario.SlotName]), (scenario.Environment, [scenario.SlotName])));
        await PassAsync(scenario);
        await DeployedAsync(id, ReleaseStepGroup.KeyAt(IntentReleasePath.KeyOf(staging), scenario.SlotName));

        // When
        var inStaging = await ActivityAsync(staging.Id);
        var ofTheResource = await ActivityAsync(scenario.Resource.Id);

        // Then
        Assert.IsEmpty(inStaging.Items);
        var row = ofTheResource.Items.Single();
        Assert.AreEqual(id, row.Id);
        Assert.AreEqual(new ChangeCountsDto(1, 0, 0, true), row.Changes);
        Assert.AreSequenceEqual([scenario.SlotName], row.Slots);
        Assert.AreEqual("1.0.0", row.VersionTag);
        Assert.IsNull(row.Failure);
        Assert.IsFalse(row.CanRetry);
    }

    // Why: the Activity's filters say how many work each would leave. Counted on the page from the rows it holds, a
    // filter would say 25 where there are 40.
    [TestMethod]
    public async Task ActivityCounts_CountASubjectsOwnWork_ByType()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var staging = await EnvironmentAsync(scenario, "staging");
        await ReleaseAsync(
            scenario,
            await PublishToAsync(scenario, "1.0.0", null, (staging, [scenario.SlotName]), (scenario.Environment, [scenario.SlotName])));

        // When
        await using var reading = _database.NewContext();
        var handler = new CountActivityQueryHandler(new WorkflowRepository(reading), DeliveryScenario.ActivitySubjects(reading));
        var inStaging = await handler.Handle(new CountActivityQuery(staging.Id), CancellationToken.None);
        var ofTheResource = await handler.Handle(new CountActivityQuery(scenario.Resource.Id), CancellationToken.None);

        // Then
        Assert.AreEqual(0, inStaging.Total);
        Assert.AreEqual(1, ofTheResource.ByType.Single(count => count.Type == WorkflowType.Release).Count);
        Assert.AreEqual(ofTheResource.ByType.Sum(count => count.Count), ofTheResource.Total);
        Assert.AreEqual(0, ofTheResource.ByType.Single(count => count.Type == WorkflowType.Drain).Count);
    }

    // Why: the resource's page names the resource already. Its whole name as the title says the resource twice, while
    // the spec version and the revision are what tell two of its releases apart.
    [TestMethod]
    public async Task AResourcesRelease_IsTitledByItsSpecVersion_AndByItsRevisionAboveTheFirst()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var versionId = await PublishAsync(scenario, "1.0.0");
        var first = await ReleaseAsync(scenario, versionId);

        // A version is released once, so a later revision of its name is laid out by hand: what is tested is how the
        // title says the revision a name carries.
        var entering = DestinationStepGroup.Entering(
            IntentReleasePath.KeyOf(scenario.Environment), scenario.Environment.ToRef(), scenario.Environment.Name.ToString(),
            isProduction: true, after: []);
        var again = ReleaseWorkflow.AlongPath(
            scenario.Resource.ToRef(),
            EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, versionId),
            [entering, DestinationStepGroup.Exiting(entering, scenario.Environment.Name.ToString(), [])],
            scenario.ActorId,
            ReleaseNameResolver.NameOf(scenario.Resource.Name, "1.0.0", revision: 2).ToString());
        _database.Context.Workflows.Add(again);
        await _database.Context.SaveChangesAsync();

        // When
        var firstRead = await ReadAsync(first);
        var againRead = await ReadAsync(again.Id);

        // Then
        Assert.AreEqual("Release 1.0.0", firstRead.Title);
        Assert.AreEqual("Release 1.0.0 (r2)", againRead.Title);
        Assert.AreEqual(
            ReleaseNameResolver.NameOf(scenario.Resource.Name, "1.0.0").ToString(), ((ReleaseWorkflowDto)firstRead).Name,
            "The release's name stays its identifier.");
    }

    /// <summary>The release's workflow as <paramref name="principal"/>, or nobody in particular, reads it.</summary>
    private async Task<WorkflowDto> ReadAsync(Guid id, ICurrentPrincipal? principal = null)
    {
        await using var reading = _database.NewContext();

        return (await new GetWorkflowQueryHandler(new WorkflowRepository(reading), DeliveryScenario.Details(reading, principal), DeliveryScenario.ActivitySubjects(reading, principal))
            .Handle(new GetWorkflowQuery(id), CancellationToken.None))!;
    }

    private async Task<Page<WorkflowSummaryDto>> ActivityAsync(Guid subjectId, params string[] types)
    {
        await using var reading = _database.NewContext();

        return await new ListActivityQueryHandler(new WorkflowReadStore(reading), new WorkflowRepository(reading), DeliveryScenario.Details(reading), DeliveryScenario.ActivitySubjects(reading))
            .Handle(new ListActivityQuery(new ListActivityFilter(subjectId, types), Everything), CancellationToken.None);
    }

    // Why: an environment's slots go in the order the environment gives them. A slot depending on another is deployed
    // only once that one is, so a canary slot is met first.
    [TestMethod]
    public async Task AnEnvironmentsSlots_AreDeployedInTheOrderTheEnvironmentGivesThem()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var staging = await EnvironmentAsync(
            scenario, "staging",
            slots: [new SlotDefinition("canary", null), new SlotDefinition("eu", null), new SlotDefinition("us", null, dependsOn: ["canary", "eu"])]);
        var key = IntentReleasePath.KeyOf(staging);

        // When
        var id = await ReleaseAsync(scenario, await PublishToAsync(scenario, "1.0.0", null, (staging, ["canary", "eu", "us"])));

        // Then
        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        var entry = release.EntryGates.Single();

        Assert.AreSequenceEqual([entry.Key], release.FindGroup(ReleaseStepGroup.KeyAt(key, "canary"))!.DependsOn);
        Assert.AreSequenceEqual(
            [entry.Key, ReleaseStepGroup.KeyAt(key, "canary"), ReleaseStepGroup.KeyAt(key, "eu")],
            release.FindGroup(ReleaseStepGroup.KeyAt(key, "us"))!.DependsOn);
        Assert.AreSequenceEqual([ReleaseStepGroup.KeyAt(key, "us")], release.ExitOf(entry)!.DependsOn);
    }

    // Why: a stage may set its own order (ADR015). Its rounds, stored with the version and read back, replace the
    // environment's: the slots of a round go together, each round after the one before — here the slot the environment
    // orders last goes first, beside one it does not wait for.
    [TestMethod]
    public async Task AStageWithRoundsOfItsOwn_IsDeployedInThem_NotInTheEnvironmentsOrder()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var staging = await EnvironmentAsync(
            scenario, "staging",
            slots: [new SlotDefinition("canary", null), new SlotDefinition("eu", null), new SlotDefinition("us", null, dependsOn: ["canary", "eu"])]);
        var key = IntentReleasePath.KeyOf(staging);

        Guid versionId;
        await using (var writing = _database.NewContext())
        {
            var spec = (await new InstanceSpecRepository(writing).GetBySubjectIdAsync(scenario.Resource.Id))!;
            versionId = spec.PublishNewVersion(
                "1.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId,
                intent: PlacementIntent.Of(new PlacementIntentEntry(
                    staging.ToRef(), ["canary", "eu", "us"], slotRounds: [["us", "eu"], ["canary"]]))).Id;
            await writing.SaveChangesAsync();
        }

        // When
        var id = await ReleaseAsync(scenario, versionId);

        // Then
        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        var entry = release.EntryGates.Single();

        Assert.AreSequenceEqual([entry.Key], release.FindGroup(ReleaseStepGroup.KeyAt(key, "us"))!.DependsOn);
        Assert.AreSequenceEqual([entry.Key], release.FindGroup(ReleaseStepGroup.KeyAt(key, "eu"))!.DependsOn);
        Assert.AreSequenceEqual(
            [entry.Key, ReleaseStepGroup.KeyAt(key, "us"), ReleaseStepGroup.KeyAt(key, "eu")],
            release.FindGroup(ReleaseStepGroup.KeyAt(key, "canary"))!.DependsOn);
        Assert.AreSequenceEqual([ReleaseStepGroup.KeyAt(key, "canary")], release.ExitOf(entry)!.DependsOn);
    }

    // Why: a placement the version stops naming in an environment it still runs in goes inside that environment: after
    // what the release deploys there, so the new placement stands before the old one goes, and before the exit gate, so
    // the next environment is entered only once it is gone.
    [TestMethod]
    public async Task APlacementLeftInAnEnvironmentStillOnThePath_IsTakenAwayAfterItsDeploys_AndBeforeItsExit()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var staging = await EnvironmentAsync(scenario, "staging", slots: [new SlotDefinition("eu", null), new SlotDefinition("us", null)]);
        var key = IntentReleasePath.KeyOf(staging);
        var placedBy = await PublishToAsync(scenario, "1.0.0", Deletable, (staging, ["eu", "us"]));
        var leaving = await PlacedAsync(scenario, staging, "us", placedBy);

        // When
        var id = await ReleaseAsync(scenario, await PublishToAsync(scenario, "1.1.0", Deletable, (staging, ["eu"])));

        // Then
        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        var entry = release.EntryGates.Single();
        var teardown = release.InstanceStepGroups.OfType<TeardownStepGroup>().Single();

        Assert.AreSequenceEqual([Keys.Policy, Keys.Destination], [.. entry.Steps.Select(step => step.Key)]);
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.DecommissionTime], release.PolicyCheckpointsOf(teardown.Key, Keys.Policy));
        Assert.AreEqual(leaving, teardown.RequireInstance().Id);
        Assert.AreSequenceEqual([entry.Key, ReleaseStepGroup.KeyAt(key, "eu")], teardown.DependsOn);
        Assert.AreSequenceEqual([teardown.Key], release.ExitOf(entry)!.DependsOn);
    }

    // Why: a release made while an environment is still being built has to deploy there once it is built. Laid out from
    // the slots that stood when it was made, it passed the environment's gates with nothing to deploy, and read as
    // deployed.
    [TestMethod]
    public async Task ASlotNotBuiltYet_IsLaidOut_SoTheReleaseDeploysThereOnceItIsBuilt()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var building = await EnvironmentAsync(scenario, "staging", built: false);

        // When
        var id = await ReleaseAsync(scenario, await PublishToAsync(scenario, "1.0.0", null, (building, [scenario.SlotName])));

        // Then
        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        Assert.AreEqual(
            ReleaseStepGroup.KeyAt(IntentReleasePath.KeyOf(building), scenario.SlotName),
            release.InstanceStepGroups.OfType<ReleaseStepGroup>().Single().Key);
    }

    // Why: entered with a slot still not built and nothing building it, the release cannot do what it says there.
    // Passed over, it would end as deployed. Failed, the whole release read as failed although the stages before it stood
    // (finding 57 of the AKS install test of 1.0.0). So it waits there, saying why, and nothing is placed meanwhile.
    [TestMethod]
    public async Task EnteringWithASlotNotBuilt_AndNothingBuildingIt_WaitsAtTheDestination_SayingWhy()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var building = await EnvironmentAsync(scenario, "staging", built: false);
        var id = await ReleaseAsync(scenario, await PublishToAsync(scenario, "1.0.0", null, (building, [scenario.SlotName])));

        // When
        await PassAsync(scenario);

        // Then
        var destination = (await GroupAsync(id, DestinationStepGroup.EnteringKeyOf(IntentReleasePath.KeyOf(building))))
            .FindStep(Keys.Destination)!;
        Assert.AreEqual(StepStatus.Waiting, destination.Status);
        StringAssert.Contains(destination.Reason, $"Slot '{scenario.SlotName}' of {building.Name} is not built");
        Assert.IsFalse(await _database.NewContext().WorkloadInstances.AnyAsync(
            instance => instance.SubjectRef == scenario.Resource.ToRef()));
    }

    // Why: the end of the environment's provision looks at waiting releases again; once the slot stands, the release
    // goes on there by itself, with no retry.
    [TestMethod]
    public async Task AReleaseWaitingForAnUnbuiltSlot_GoesOn_OnceTheSlotIsBuilt()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var building = await EnvironmentAsync(scenario, "staging", built: false);
        var id = await ReleaseAsync(scenario, await PublishToAsync(scenario, "1.0.0", null, (building, [scenario.SlotName])));
        await PassAsync(scenario);

        // When
        await using (var writing = _database.NewContext())
        {
            var slot = await writing.SlotInstances.SingleAsync(instance => instance.EnvironmentRef == building.ToRef());
            slot.RecordObservedState(
                new EnvironmentObservedState(
                    slot.Desired.EnvironmentVersionRef, slot.Desired.Signature, slot.Desired.BlueprintVersionRef, null,
                    HealthStatus.Healthy, "built"),
                DateTimeOffset.UtcNow, scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        await PassAsync(scenario);

        // Then
        var destination = (await GroupAsync(id, DestinationStepGroup.EnteringKeyOf(IntentReleasePath.KeyOf(building))))
            .FindStep(Keys.Destination)!;
        Assert.AreEqual(StepStatus.Succeeded, destination.Status);
    }

    /// <summary>The resource standing in <paramref name="slotName"/> of <paramref name="environment"/>, placed by <paramref name="versionId"/>.</summary>
    private async Task<Guid> PlacedAsync(DeliveryScenario scenario, DeliveryEnvironment environment, string slotName, Guid versionId)
    {
        var slot = await _database.Context.SlotInstances.SingleAsync(
            candidate => candidate.EnvironmentRef == environment.ToRef() && candidate.SlotName == slotName);

        var placement = WorkloadInstance.For(
            InstanceType.Resource, scenario.Resource.ToRef(), environment.ToRef(), slot.Id, slotName,
            new DesiredState(scenario.BlueprintVersionRef(), null, EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, versionId), null, null),
            scenario.OwnerId, scenario.ActorId);

        _database.Context.WorkloadInstances.Add(placement);
        await _database.Context.SaveChangesAsync();
        return placement.Id;
    }

    // ── Leaving ──

    // Why: a version that stops naming an environment leaves its placement there. The release enters that environment
    // only to take the placement away, as a teardown of it, between the environment's entry gate and its exit gate.
    [TestMethod]
    public async Task AVersionThatLeavesAnEnvironment_LeavesIt_AndTearsDownThePlacementThere()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var (placementId, staging) = await StandingAsync(scenario, Deletable);

        // When
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.1.0", staging, Deletable));

        // Then
        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        var leaving = release.EntryGates.Single(group => group.Leaves);
        var teardown = release.InstanceStepGroups.OfType<TeardownStepGroup>().Single();

        Assert.AreEqual(scenario.Environment.Id, leaving.EnvironmentRef.Id);
        Assert.IsNull(leaving.NodeKey);
        Assert.AreSequenceEqual([Keys.Destination], [.. leaving.Steps.Select(step => step.Key)]);
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.DecommissionTime], release.PolicyCheckpointsOf(teardown.Key, Keys.Policy));
        Assert.AreEqual(placementId, teardown.RequireInstance().Id);
        Assert.Contains(leaving.Key, teardown.DependsOn);
        Assert.AreSequenceEqual([teardown.Key], release.ExitOf(leaving)!.DependsOn);
    }

    /// <summary>A retention that lets the release destroy what it no longer names, with no grace and no snapshot.</summary>
    private static RetentionPolicy Deletable => new(false, null, false);

    // Why: a resource is never destroyed by a version that stopped naming it while its retention protects it (ADR005).
    // The release leaves it standing, and lays out no group that would take it away.
    [TestMethod]
    public async Task AProtectedPlacementAVersionLeaves_IsKept()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var (_, staging) = await StandingAsync(scenario, RetentionPolicy.Protected);

        // When
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.1.0", staging, RetentionPolicy.Protected));

        // Then
        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;

        Assert.IsFalse(release.DestinationStepGroups.Any(group => group.Leaves));
        Assert.IsFalse(release.InstanceStepGroups.OfType<TeardownStepGroup>().Any());
    }

    // ── Read as a release ──

    // Why: a release's outcome is the server's, worked out from its groups (ADR015). A release held for approval at its
    // destination that read as in progress would hide that somebody has to act.
    [TestMethod]
    public async Task AReleaseHeldForApproval_IsReadAsAwaitingApproval()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        await scenario.SeedPromotionApprovalAsync(_database);
        var id = await ReleaseAsync(scenario, await PublishAsync(scenario, "1.0.0"));
        await PassAsync(scenario);

        // When
        await using var reading = _database.NewContext();
        var release = await new ReleaseReader(
                new WorkflowRepository(reading), new GroupExecutionRepository(reading), new ComponentRepository(reading),
                new ResourceRepository(reading), new InstanceSpecRepository(reading), new EnvironmentRepository(reading))
            .FindAsync(id, CancellationToken.None);

        // Then
        Assert.IsNotNull(release);
        Assert.AreEqual(id, release.Id);
        Assert.AreEqual(ReleaseOutcome.AwaitingApproval, release.Outcome);
    }

    private async Task FreezeAsync(DeliveryScenario scenario, bool frozen)
    {
        await using var writing = _database.NewContext();

        var environment = (await new EnvironmentRepository(writing).GetAsync(scenario.Environment.Id))!;

        if (frozen)
            environment.FreezeReleases("Change freeze.", scenario.ActorId);
        else
            environment.UnfreezeReleases(scenario.ActorId);

        await writing.SaveChangesAsync();
    }
}
