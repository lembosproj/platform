using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// The one next step for a placement and for a run (ADR012), and redeploying the version in force, which it offers. The
/// advice and the command are checked together: a step the command refuses would be a button that fails.
/// </summary>
[TestClass]
public class NextStepTests
{
    private const string Bucket = "aws_s3_bucket.this";
    private const string Role = "aws_iam_role.reader";

    private OrchestratorDatabase _database = null!;
    private string _roleValues = """{"id":"reader-id","name":"reader"}""";
    private TranscriptFolder _transcripts = null!;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _transcripts = new TranscriptFolder();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _database.Dispose();
        _transcripts.Dispose();
    }

    // ── What the version in force is redeployed for ──

    // Why: until now a person had to publish a version that changes nothing to get a failed placement going. The step
    // must offer the version in force, and it must be the run the command accepts.
    [TestMethod]
    public async Task APlacementWhoseWorkCannotBeRetried_AndWhereNothingStands_IsRedeployed()
    {
        // Given: a run that failed, in a workflow nobody can retry any more
        var scenario = await SeedAsync();
        var run = await RedeployAsync(scenario);
        await FailAsync(run, AttemptStatus.Superseded);

        // When
        var step = await OfPlacementAsync(scenario);

        // Then
        Assert.AreEqual(NextStepAction.Redeploy, step!.Action);
        Assert.AreEqual(scenario.Placement.Id, step.InstanceId);
        Assert.IsNull(step.WorkflowId);
        Assert.Contains("nothing is deployed", step.Reason);
        Assert.AreNotEqual(run, await RedeployAsync(scenario));
    }

    [TestMethod]
    public async Task ADriftedPlacement_IsRedeployed_ToPutBackWhatChanged()
    {
        // Given
        var scenario = await DeployedAsync();
        var check = await CheckForDriftAsync(scenario, [new DriftedResourceInput(Bucket, "Changed", ["acl"])], [Role]);

        // When
        var step = await OfPlacementAsync(scenario);
        var onTheCheck = await OfRunAsync(check);

        // Then
        Assert.AreEqual(NextStepAction.Redeploy, step!.Action);
        Assert.Contains("puts back what changed", step.Effect!);
        Assert.IsFalse(step.NeedsApproval);
        // The check's own page says the same, or two pages would give two answers.
        Assert.AreEqual(step.Action, onTheCheck!.Action);
        Assert.AreEqual(step.InstanceId, onTheCheck.InstanceId);
    }

    [TestMethod]
    public async Task APlacementDeletedOutsideLembos_IsRedeployed_ToMakeItAgain()
    {
        // Given
        var scenario = await DeployedAsync();
        await CheckForDriftAsync(scenario, [new DriftedResourceInput(Bucket, "Gone"), new DriftedResourceInput(Role, "Gone")], []);

        // When
        var step = await OfPlacementAsync(scenario);

        // Then
        Assert.AreEqual(NextStepAction.Redeploy, step!.Action);
        Assert.Contains("deleted outside Lembos", step.Reason);
        Assert.Contains("makes what was deleted", step.Effect!);
    }

    // Why: a placement torn down while its version still names the slot used to come back only with a new version. Run
    // again, it is the same placement, of the same build, and not a second row beside the one that ended.
    [TestMethod]
    public async Task ATornDownPlacement_ItsVersionStillNames_IsRedeployed_AsTheSamePlacementAndBuild()
    {
        // Given
        var scenario = await DeployedAsync();
        await ChangeAsync(scenario, placement =>
        {
            placement.StartTerminating("Not needed.", null);
            placement.Decommission(Made(Guid.CreateVersion7()), DateTimeOffset.UtcNow, null);
            placement.CompleteTermination(null);
        });

        // When
        var step = await OfPlacementAsync(scenario);
        await RedeployAsync(scenario);

        // Then
        Assert.AreEqual(NextStepAction.Redeploy, step!.Action);
        Assert.Contains("torn down", step.Reason);

        await using var reading = _database.NewContext();
        var placement = await reading.WorkloadInstances.SingleAsync();
        Assert.AreEqual(scenario.Placement.Id, placement.Id);
        Assert.AreEqual(InstanceLifecycle.Pending, placement.Lifecycle);
        Assert.AreEqual(scenario.Artifact.ToRef(), placement.Desired.ArtifactRef);
    }

    // Why: the point of a redeploy is that nobody publishes a version that changes nothing. A new version made on the
    // way would fill the version list again, and the run must be told apart from a rollback and from a release.
    [TestMethod]
    public async Task ARedeploy_MakesNoVersion_AndPlansTheVersionInForceAtThisPlacementOnly()
    {
        // Given
        var scenario = await DeployedAsync();
        var version = await VersionInForceAsync(scenario);

        // When
        var id = await RedeployAsync(scenario);

        // Then
        await using var reading = _database.NewContext();
        var spec = (await new InstanceSpecRepository(reading).GetBySubjectIdAsync(scenario.Component.Id))!;
        Assert.AreEqual(version, spec.Versions.Single().Id);

        var run = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        var group = (ReleaseStepGroup)run.InstanceStepGroups.Single();
        Assert.IsTrue(run.Redeploys);
        Assert.IsFalse(run.WalksPath);
        Assert.IsFalse(group.IsRollback);
        Assert.AreEqual(version, group.SpecVersionRef!.Id);
        Assert.AreEqual(scenario.Artifact.ToRef(), group.ArtifactRef);
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
            run.PolicyCheckpointsOf(group.Key, InstanceWorkflow.Keys.Policy));
    }

    // ── Where nothing is to do, or nothing is offered ──

    [TestMethod]
    public async Task APlacementThatStandsAsLembosLeftIt_HasNoNextStep()
    {
        var scenario = await DeployedAsync();
        Assert.IsNull(await OfPlacementAsync(scenario));

        await CheckForDriftAsync(scenario, [], [Bucket, Role]);
        Assert.IsNull(await OfPlacementAsync(scenario));
    }

    // Why: a step offered while work holds the placement would be refused, or would race it.
    [TestMethod]
    public async Task APlacementWhereWorkIsOpen_HasNoNextStep_AndIsNotRedeployed()
    {
        // Given
        var scenario = await DeployedAsync();
        await CheckForDriftAsync(scenario, [new DriftedResourceInput(Bucket, "Changed", ["acl"])], [Role]);
        var run = await RedeployAsync(scenario);

        // When
        var step = await OfPlacementAsync(scenario);
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RedeployAsync(scenario));

        // Then
        Assert.IsNull(step);
        Assert.IsNull(await OfRunAsync(run));
        Assert.Contains("already running", refused.Message);
    }

    // Why: a newer version comes here only along its release path, past the gates of the environments before this one.
    // A redeploy must not be a way round them, and the page must say so rather than show nothing.
    [TestMethod]
    public async Task ANewerVersionInForce_IsNotRunHere_AndTheStepSaysItsReleaseBringsIt()
    {
        // Given
        var scenario = await DriftedAsync();
        await ChangeSpecAsync(scenario, spec => Publish(spec, scenario, "2.0.0"));

        // When / Then
        await AssertNotOfferedAsync(scenario, "A release of 2.0.0 brings it here");
    }

    [TestMethod]
    public async Task ASlotTheVersionNoLongerNames_IsNotRedeployed()
    {
        // Given
        var scenario = await DriftedAsync();
        await ChangeSpecAsync(scenario, spec => spec.PublishNewVersion(
            "2.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId));

        // When / Then
        await AssertNotOfferedAsync(scenario, scenario.SlotName);
    }

    // Why: a freeze and a suspension stop releases into an environment. A redeploy deploys there too, so it is no way
    // round either of them.
    [TestMethod]
    public async Task WhileReleasesAreFrozen_NothingIsRedeployed()
    {
        var scenario = await DriftedAsync();

        await FreezeAsync(scenario);

        await AssertNotOfferedAsync(scenario, "Year-end close.");
    }

    [TestMethod]
    public async Task WhileReleasesAreSuspended_NothingIsRedeployed()
    {
        var scenario = await DriftedAsync();
        await ChangeSpecAsync(scenario, spec => spec.SuspendReleases("Incident.", null, null, scenario.ActorId));

        await AssertNotOfferedAsync(scenario, "Incident.");
    }

    // Why: quarantine stops a build from shipping, whoever asks for it and by which button.
    [TestMethod]
    public async Task AQuarantinedBuild_IsNotRedeployed()
    {
        var scenario = await DriftedAsync();

        await using (var writing = _database.NewContext())
        {
            (await new ArtifactRepository(writing).GetAsync(scenario.Artifact.Id))!.Quarantine("CVE-2026-0002", scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        await AssertNotOfferedAsync(scenario, "CVE-2026-0002");
    }

    // Why: an object the chart does not install stays whatever the version does. Offered a run, a person would approve
    // one that changes nothing, and the placement would read drifted again at the next check.
    [TestMethod]
    public async Task DriftThatIsOnlyExtraObjects_OffersNothing_AndSaysWhatToDo()
    {
        var scenario = await DeployedAsync();
        await CheckForDriftAsync(scenario, [new DriftedResourceInput("shop/ServiceAccount/stray", "Extra")], [Bucket, Role]);

        var step = await OfPlacementAsync(scenario);

        Assert.AreEqual(NextStepAction.None, step!.Action);
        Assert.IsNull(step.Effect);
        Assert.Contains("Remove them by hand", step.Reason);
    }

    // ── Policy ──

    // Why: an earlier approval never counts for a new plan, so the page says before the click that people are asked.
    [TestMethod]
    public async Task WherePolicyAsksForApproval_TheStepSaysSo()
    {
        var scenario = await DriftedAsync();
        await SeedPolicyAsync(scenario, blocks: false);

        var step = await OfPlacementAsync(scenario);

        Assert.AreEqual(NextStepAction.Redeploy, step!.Action);
        Assert.IsTrue(step.NeedsApproval);
    }

    // Why: a redeploy meets before-deploy policy as a release does. Offered while policy blocks it, it would fail at
    // the click.
    [TestMethod]
    public async Task WherePolicyBlocksIt_NothingIsOffered_AndTheCommandIsRefused()
    {
        var scenario = await DriftedAsync();
        await SeedPolicyAsync(scenario, blocks: true);

        await AssertNotOfferedAsync(scenario, "policy");
    }

    // ── Work that is gone on with ──

    // Why: a failed run keeps its Retry, which keeps what passed. The placement must name the same step, or its page
    // would start new work beside work that can go on.
    [TestMethod]
    public async Task AFailedRun_IsRetried_AndThePlacementSaysTheSame()
    {
        // Given
        var scenario = await SeedAsync();
        var run = await RedeployAsync(scenario);
        await FailAsync(run);

        // When
        var onTheRun = await OfRunAsync(run);
        var onThePlacement = await OfPlacementAsync(scenario);

        // Then
        Assert.AreEqual(NextStepAction.Retry, onTheRun!.Action);
        Assert.AreEqual(run, onTheRun.WorkflowId);
        Assert.AreEqual(onTheRun.Action, onThePlacement!.Action);
        Assert.AreEqual(run, onThePlacement.WorkflowId);
    }

    // Why: a retry deploys as the first attempt did. Accepted while releases are frozen, it would be a way round the
    // freeze that the run itself was refused by.
    [TestMethod]
    public async Task ARedeployThatFailed_IsNotRetried_WhileReleasesAreFrozen()
    {
        var scenario = await SeedAsync();
        var run = await RedeployAsync(scenario);
        await FailAsync(run);
        await FreezeAsync(scenario);

        await AssertNotRetriedAsync(scenario, run, "Year-end close.");
    }

    // Why: the attempt holds the version it was made with. Retried after a newer one came into force, it would deploy
    // the old one.
    [TestMethod]
    public async Task ARedeployThatFailed_IsNotRetried_OnceAnotherVersionIsInForce()
    {
        var scenario = await SeedAsync();
        var run = await RedeployAsync(scenario);
        await FailAsync(run);
        await ChangeSpecAsync(scenario, spec => Publish(spec, scenario, "2.0.0"));

        await AssertNotRetriedAsync(scenario, run, "A release of 2.0.0 brings it here");
    }

    // Why: a retry is refused where policy blocks it, so a step offered with the block in its reason fails at the click.
    [TestMethod]
    public async Task AFailedRun_ThatPolicyBlocksNow_IsNotOfferedARetry()
    {
        var scenario = await SeedAsync();
        var run = await RedeployAsync(scenario);
        await FailAsync(run);
        await SeedPolicyAsync(scenario, blocks: true);

        await AssertNotRetriedAsync(scenario, run, "Only charts are deployed here.");
        Assert.AreEqual(NextStepAction.None, (await OfPlacementAsync(scenario))!.Action);
    }

    [TestMethod]
    public async Task AFailedRun_IsNotOfferedARetry_WhileOtherWorkHoldsThePlacement()
    {
        // Given: a drift check that failed, and a run that holds the same placement now
        var scenario = await DeployedAsync();
        var check = await RequestDriftCheckAsync(scenario);
        await FailAsync(check);
        await RedeployAsync(scenario);

        // When / Then
        await AssertNotRetriedAsync(scenario, check, "already running");
    }

    // Why: a check has no step that changes anything. Asked for one, its page failed to load, just when a person opened
    // it to see what went wrong.
    [TestMethod]
    public async Task ADriftCheckThatFailed_IsCheckedAgain_AndItsPageCanBeRead()
    {
        var scenario = await DeployedAsync();
        var check = await RequestDriftCheckAsync(scenario);
        await FailAsync(check);

        var step = await OfRunAsync(check);

        Assert.AreEqual(NextStepAction.Retry, step!.Action);
        Assert.AreEqual(check, step.WorkflowId);
        Assert.Contains("Checks for drift again", step.Effect!);
        Assert.IsFalse(step.NeedsApproval);
    }

    // Why: a run that failed long ago keeps its page. Once other work has settled the placement, a step there would
    // send a person to deploy over it.
    [TestMethod]
    public async Task AFailedRun_HasNothingLeftToDo_OnceOtherWorkHasRunThere()
    {
        // Given
        var scenario = await SeedAsync();
        var failed = await RedeployAsync(scenario);
        await FailAsync(failed);
        await SucceedAsync(scenario, await RedeployAsync(scenario));

        // When
        var step = await OfRunAsync(failed);

        // Then
        Assert.AreEqual(NextStepAction.None, step!.Action);
        Assert.Contains("Other work has run there since", step.Reason);
        Assert.IsNull(await OfPlacementAsync(scenario));
    }

    // Why: the check finds drift in the deployment that still stands, while a later run that failed can go on. Two pages
    // that name two steps would have two people work on one placement.
    [TestMethod]
    public async Task ADriftCheckAfterAFailedRun_NamesTheStepThePlacementNames()
    {
        // Given
        var scenario = await DeployedAsync();
        var failed = await RedeployAsync(scenario);
        await FailAsync(failed);
        var check = await CheckForDriftAsync(scenario, [new DriftedResourceInput(Bucket, "Changed", ["acl"])], [Role]);

        // When
        var onTheCheck = await OfRunAsync(check);
        var onThePlacement = await OfPlacementAsync(scenario);

        // Then
        Assert.AreEqual(NextStepAction.Retry, onThePlacement!.Action);
        Assert.AreEqual(onThePlacement.Action, onTheCheck!.Action);
        Assert.AreEqual(failed, onTheCheck.WorkflowId);
    }

    // Why: the placement reads as being torn down for ever, and with no step a person sees no way out.
    [TestMethod]
    public async Task ATeardownThatStopped_AndCannotBeRetried_SaysToKeepThePlacement()
    {
        var scenario = await DeployedAsync();
        await FailAsync(await TearDownAsync(scenario), AttemptStatus.Superseded);

        var step = await OfPlacementAsync(scenario);

        Assert.AreEqual(NextStepAction.None, step!.Action);
        Assert.Contains("Keep the placement first", step.Reason);
    }

    [TestMethod]
    public async Task ATeardownThatStopped_IsRetried_UntilThePlacementIsKept()
    {
        // Given
        var scenario = await DeployedAsync();
        var teardown = await TearDownAsync(scenario);
        await FailAsync(teardown);

        // When / Then
        var step = await OfPlacementAsync(scenario);
        Assert.AreEqual(NextStepAction.Retry, step!.Action);
        Assert.AreEqual(teardown, step.WorkflowId);
        Assert.Contains("Goes on with the teardown", step.Effect!);
        Assert.AreEqual(NextStepAction.Retry, (await OfRunAsync(teardown))!.Action);

        // Given: a person keeps it, so the same teardown would be refused
        await ChangeAsync(scenario, placement => placement.Keep(scenario.ActorId));

        // When / Then
        Assert.IsNull(await OfPlacementAsync(scenario));
        Assert.AreEqual(NextStepAction.None, (await OfRunAsync(teardown))!.Action);
    }

    [TestMethod]
    public async Task ARunThatSucceeded_HasNoNextStep()
    {
        var scenario = await SeedAsync();
        var run = await RedeployAsync(scenario);
        await SucceedAsync(scenario, run);

        Assert.IsNull(await OfRunAsync(run));
    }

    // ── What the state lost ──

    // Why: a state put back from an old copy no longer records a resource that the deployment left. The tool would make
    // it a second time. The check must name it with its ID, and the adoption must import exactly that.
    [TestMethod]
    public async Task AResourceTheStateNoLongerRecords_IsFoundByTheCheck_AndAdoptedByItsId()
    {
        // Given
        var scenario = await DeployedAsync();

        // When: the tool read the bucket only
        await CheckForDriftAsync(scenario, [], [Bucket]);
        var step = await OfPlacementAsync(scenario);

        // Then
        Assert.AreEqual(NextStepAction.Adopt, step!.Action);
        Assert.AreEqual(scenario.Placement.Id, step.InstanceId);
        var resource = step.Resources.Single();
        Assert.AreEqual(Role, resource.Address);
        Assert.AreEqual("reader-id", resource.ExistingId);
        Assert.AreEqual(AdoptionChoice.Adopt, resource.Choice);

        // When
        var run = await RedeployAsync(scenario, Role);

        // Then
        await using var reading = _database.NewContext();
        var group = (await new GroupExecutionRepository(reading).ListForAttemptAsync(run, 1))
            .Single(execution => execution.InstanceId == scenario.Placement.Id);
        var import = group.Imports.Single();
        Assert.AreEqual(Role, import.Address);
        Assert.AreEqual("reader-id", import.Id);
        Assert.IsFalse(import.Replace);
    }

    // Why: a resource with no known ID cannot be adopted. Left out without a word, the run offered would make it a
    // second time.
    [TestMethod]
    public async Task AResourceTheStateLost_WhoseIdIsNotKnown_IsNamed_AndNothingIsOffered()
    {
        _roleValues = """{"name":"reader"}""";
        var scenario = await DeployedAsync();
        await CheckForDriftAsync(scenario, [], [Bucket]);

        var step = await OfPlacementAsync(scenario);

        Assert.AreEqual(NextStepAction.None, step!.Action);
        Assert.Contains(Role, step.Reason);
        Assert.Contains("Import by hand first", step.Reason);
    }

    // Why: an adoption imports by what the check found, never by what a caller sends. An address the check did not find
    // could put somebody else's resource under this placement, whose teardown would then destroy it.
    [TestMethod]
    public async Task AdoptingWhatTheCheckDidNotFind_IsRefused()
    {
        var scenario = await DeployedAsync();
        await CheckForDriftAsync(scenario, [], [Bucket]);

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => RedeployAsync(scenario, "aws_s3_bucket.someone_elses"));

        Assert.Contains("found nothing outside the state", refused.Message);
    }

    // Why: the two lists are compared only where both are whole. A cut list, or work that has changed the placement
    // since, would report resources as lost that are in the state, or that were removed on purpose.
    [TestMethod]
    public async Task AListThatWasCutShort_ReportsNothingAsLost()
    {
        var scenario = await DeployedAsync();

        await CheckForDriftAsync(scenario, [], [Bucket], unchangedOmitted: 1);

        Assert.IsNull(await OfPlacementAsync(scenario));
    }

    [TestMethod]
    public async Task AnApplyThatStartedSinceTheDeployment_LeavesTheListsUncompared()
    {
        // Given: a later run whose apply started, and failed
        var scenario = await DeployedAsync();
        var run = await RedeployAsync(scenario);
        await FailAsync(run, AttemptStatus.Superseded, InstanceWorkflow.Keys.Apply);

        // When
        await CheckForDriftAsync(scenario, [], [Bucket]);

        // Then
        await using var reading = _database.NewContext();
        var placement = await reading.WorkloadInstances.SingleAsync();
        Assert.IsFalse(placement.HasDrifted);
    }

    // ── Fixture ──

    private static EntityRef Made(Guid by) => EntityRef.To(AutomationEntityTypes.GroupExecution, by);

    private static InstanceSpecVersion Publish(InstanceSpec spec, DeliveryScenario scenario, string tag) =>
        spec.PublishNewVersion(
            tag, scenario.BlueprintVersionRef(), null, scenario.ActorId, null,
            intent: PlacementIntent.Of(new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName])));

    /// <summary>The scenario with a version in force that places the component in the slot, released there and not built yet.</summary>
    private async Task<DeliveryScenario> SeedAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        _database.Context.PlacementRules.Add(TestData.PlacementRule(
            scenario.OwnerId, scenario.ActorId, "floor", environment: EnvironmentSelector.Any));

        var spec = new InstanceSpec(InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        var version = Publish(spec, scenario, "1.0.0");
        _database.Context.InstanceSpecs.Add(spec);

        scenario.Placement.SetDesiredState(
            new DesiredState(
                scenario.BlueprintVersionRef(), scenario.Artifact.ToRef(),
                EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, version.Id), null, null),
            scenario.ActorId);

        await _database.Context.SaveChangesAsync();
        return scenario;
    }

    /// <summary>The same, deployed: a bucket and a role stand, as the deployment recorded them.</summary>
    private async Task<DeliveryScenario> DeployedAsync()
    {
        var scenario = await SeedAsync();
        await SucceedAsync(scenario, await RedeployAsync(scenario));
        return scenario;
    }

    /// <summary>The same, with the bucket changed outside Lembos.</summary>
    private async Task<DeliveryScenario> DriftedAsync()
    {
        var scenario = await DeployedAsync();
        await CheckForDriftAsync(scenario, [new DriftedResourceInput(Bucket, "Changed", ["acl"])], [Role]);
        return scenario;
    }

    private async Task AssertNotOfferedAsync(DeliveryScenario scenario, string because)
    {
        var step = await OfPlacementAsync(scenario);
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RedeployAsync(scenario));

        Assert.AreEqual(NextStepAction.None, step!.Action);
        Assert.Contains(because, step.Reason);
        Assert.Contains(because, refused.Message);
    }

    private async Task<NextStepAdviceDto?> OfPlacementAsync(DeliveryScenario scenario)
    {
        await using var reading = _database.NewContext();
        return await new GetInstanceNextStepQueryHandler(DeliveryScenario.NextSteps(reading))
            .Handle(new GetInstanceNextStepQuery(scenario.Placement.Id), CancellationToken.None);
    }

    private async Task<NextStepAdviceDto?> OfRunAsync(Guid workflowId)
    {
        await using var reading = _database.NewContext();
        var workflow = (await new WorkflowRepository(reading).GetAsync(workflowId))!;
        return (await DeliveryScenario.Details(reading).ReadAsync(workflow, attempt: null, CancellationToken.None))!.NextStep;
    }

    private async Task<Guid> VersionInForceAsync(DeliveryScenario scenario)
    {
        await using var reading = _database.NewContext();
        return (await new InstanceSpecRepository(reading).GetBySubjectIdAsync(scenario.Component.Id))!.EffectiveVersion!.Id;
    }

    private static InstanceWorkflowStarter Starter(OrchestratorDbContext context) =>
        new(new WorkflowRepository(context), new GroupExecutionRepository(context), DeliveryScenario.PolicyCheck(context));

    private async Task<Guid> RedeployAsync(DeliveryScenario scenario, params string[] adopt)
    {
        await using var writing = _database.NewContext();

        var id = await new RedeployInstanceCommandHandler(
                DeliveryScenario.Redeploy(writing),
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
                new GroupExecutionRepository(writing),
                Starter(writing),
                new TestPrincipal(scenario.ActorId),
                new TestOwnershipGuard())
            .Handle(new RedeployInstanceCommand(scenario.Placement.Id, adopt), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> TearDownAsync(DeliveryScenario scenario)
    {
        await using var writing = _database.NewContext();

        var id = await new TearDownWorkloadInstanceCommandHandler(
                new WorkloadInstanceRepository(writing),
                new TeardownRequestCheck(
                    new WorkloadInstanceRepository(writing), new ComponentRepository(writing), new ResourceRepository(writing),
                    new InstanceSpecRepository(writing), new BlueprintRepository(writing), new GroupExecutionRepository(writing),
                    new StateFileRepository(writing), new TestOwnershipGuard()),
                Starter(writing),
                new TestPrincipal(scenario.ActorId))
            .Handle(new TearDownWorkloadInstanceCommand(scenario.Placement.Id, "Not needed."), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    private async Task ChangeAsync(DeliveryScenario scenario, Action<WorkloadInstance> change)
    {
        await using var writing = _database.NewContext();
        change((await new WorkloadInstanceRepository(writing).GetAsync(scenario.Placement.Id))!);
        await writing.SaveChangesAsync();
    }

    private async Task ChangeSpecAsync(DeliveryScenario scenario, Action<InstanceSpec> change)
    {
        await using var writing = _database.NewContext();
        change((await new InstanceSpecRepository(writing).GetBySubjectIdAsync(scenario.Component.Id))!);
        await writing.SaveChangesAsync();
    }

    private async Task FreezeAsync(DeliveryScenario scenario)
    {
        await using var writing = _database.NewContext();
        var environment = (await new EnvironmentRepository(writing).GetAsync(scenario.Environment.Id))!;
        environment.FreezeReleases("Year-end close.", scenario.ActorId);
        await writing.SaveChangesAsync();
    }

    private async Task<Guid> RetryAsync(DeliveryScenario scenario, Guid workflowId)
    {
        await using var writing = _database.NewContext();

        var id = await new RetryWorkflowCommandHandler(
                new WorkflowRepository(writing), new EnvironmentRepository(writing), DeliveryScenario.Subjects(writing),
                new WorkloadInstanceRepository(writing), new StateFileRepository(writing), DeliveryScenario.Redeploy(writing),
                new TestOwnershipGuard(), Starter(writing), new TestPrincipal(scenario.ActorId))
            .Handle(new RetryWorkflowCommand(workflowId), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    /// <summary>The run offers no step, for the same reason that the retry is refused.</summary>
    private async Task AssertNotRetriedAsync(DeliveryScenario scenario, Guid run, string because)
    {
        var step = await OfRunAsync(run);
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RetryAsync(scenario, run));

        Assert.AreEqual(NextStepAction.None, step!.Action);
        Assert.Contains(because, step.Reason);
        Assert.Contains(because, refused.Message);
    }

    private async Task SeedPolicyAsync(DeliveryScenario scenario, bool blocks)
    {
        await using var writing = _database.NewContext();
        var policy = TestData.Policy(scenario.OwnerId, scenario.ActorId, "deploys", scope: PolicyScope.Everything);

        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            blocks ? [PolicyRule.Equals(PolicyFact.InstanceTool, "helm", "Only charts are deployed here.")] : null,
            null, null, scenario.ActorId,
            approvalRequirement: blocks ? null : new PolicyApprovalRequirement(1, ApproverScope.OwningGroupAndAbove));

        writing.Policies.Add(policy);
        await writing.SaveChangesAsync();
    }

    /// <summary>Ends the workflow's one group, and its attempt, with the step <paramref name="failing"/> failed.</summary>
    private async Task FailAsync(Guid workflowId, AttemptStatus status = AttemptStatus.Failed, string failing = InstanceWorkflow.Keys.Resolve)
    {
        await using var writing = _database.NewContext();
        var (workflow, group, execution) = await LoadAsync(writing, workflowId);

        foreach (var step in group.Steps.TakeWhile(step => step.Key != failing))
            Complete(execution, step);

        execution.StartStep(failing, null);
        execution.FailStep(failing, "The cloud said no.", null);
        execution.Cancel("A step before it failed.", null);
        workflow.EndAttempt(1, status, null, null);
        await writing.SaveChangesAsync();
    }

    /// <summary>Ends the workflow's one group as succeeded, and records what it deployed.</summary>
    private async Task SucceedAsync(DeliveryScenario scenario, Guid workflowId)
    {
        await using var writing = _database.NewContext();
        var (workflow, group, execution) = await LoadAsync(writing, workflowId);

        foreach (var step in group.Steps)
            Complete(execution, step);

        workflow.EndAttempt(1, AttemptStatus.Succeeded, null, null);

        var placement = (await new WorkloadInstanceRepository(writing).GetAsync(scenario.Placement.Id))!;
        placement.RecordDeployment(
            new Deployment(
                Made(execution.Id), DateTimeOffset.UtcNow, scenario.BlueprintVersionRef(), BlueprintToolType.Terraform,
                new TerraformContext(new PlatformState(), "standing-state"), scenario.ExecutionTarget.ToRef(),
                scenario.Artifact.ToRef(), placement.Desired.InstanceSpecVersionRef, null, null, [], InputsJson: "{}"),
            rollsBack: false, null);
        placement.RecordObservedState(
            new ObservedState(
                placement.Desired.BlueprintVersionRef, placement.Desired.ArtifactRef, null,
                HealthStatus.Healthy, "execution-agent"),
            DateTimeOffset.UtcNow);

        await writing.SaveChangesAsync();
    }

    private static async Task<(InstanceWorkflow Workflow, InstanceStepGroup Group, GroupExecution Execution)> LoadAsync(
        OrchestratorDbContext context, Guid workflowId)
    {
        var workflow = (InstanceWorkflow)(await new WorkflowRepository(context).GetAsync(workflowId))!;
        var group = workflow.InstanceStepGroups.Single();
        var execution = (await new GroupExecutionRepository(context).ListForAttemptAsync(workflowId, 1))
            .Single(candidate => candidate.GroupKey == group.Key);

        return (workflow, group, execution);
    }

    private void Complete(GroupExecution execution, Step step)
    {
        if (execution.FindStep(step.Key)!.IsEnded)
            return;

        if (step.Type == WorkflowStepType.EvaluatePolicy)
        {
            execution.CompletePolicyStep(step.Key, new EvaluatePolicyReport([PolicyEvaluationPhase.OnPlan], []), null);
            return;
        }

        execution.StartStep(step.Key, null);
        execution.CompleteStep(
            step.Key,
            step.Type switch
            {
                WorkflowStepType.ResolveConfiguration =>
                    new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), "standing-state")),
                WorkflowStepType.Plan => new PlanReport(true, 2, 0, 0),
                WorkflowStepType.ReadOutputs => new ReadOutputsReport(
                    [], [],
                    [
                        new StandingResource(Role, _roleValues),
                        new StandingResource(Bucket, """{"id":"bucket-id","acl":"private"}""")
                    ]),
                var type => StepReport.EmptyFor(type)!
            },
            null);
    }

    private async Task<Guid> RequestDriftCheckAsync(DeliveryScenario scenario)
    {
        await using var writing = _database.NewContext();

        var id = await new RequestDriftCheckCommandHandler(
                new WorkloadInstanceRepository(writing), new ComponentRepository(writing), new ResourceRepository(writing),
                Starter(writing), new TestPrincipal(scenario.ActorId), new TestOwnershipGuard())
            .Handle(new RequestDriftCheckCommand(scenario.Placement.Id), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    /// <summary>A whole drift check of the placement: what its tool read, recorded and ended.</summary>
    private async Task<Guid> CheckForDriftAsync(
        DeliveryScenario scenario, IReadOnlyList<DriftedResourceInput> drifted, IReadOnlyList<string> unchanged, int unchangedOmitted = 0)
    {
        var id = await RequestDriftCheckAsync(scenario);
        Guid executionId;

        await using (var writing = _database.NewContext())
        {
            var (_, group, execution) = await LoadAsync(writing, id);
            executionId = execution.Id;

            foreach (var step in group.Steps.Where(step => step.Key != InstanceWorkflow.Keys.Drift))
                Complete(execution, step);

            await writing.SaveChangesAsync();
        }

        await using (var writing = _database.NewContext())
        {
            await new RecordDriftCommandHandler(
                    new GroupExecutionRepository(writing), new WorkflowRepository(writing), new WorkloadInstanceRepository(writing),
                    new StepTranscriptRecorder(_transcripts.Store()), new TestPrincipal(null))
                .Handle(
                    new RecordDriftCommand(
                        executionId, InstanceWorkflow.Keys.Drift, drifted,
                        Unchanged: [.. unchanged.Select(address => new UnchangedResourceInput(address))],
                        UnchangedOmitted: unchangedOmitted),
                    CancellationToken.None);

            var workflow = (await new WorkflowRepository(writing).GetAsync(id))!;
            workflow.EndAttempt(1, AttemptStatus.Succeeded, null, null);
            await writing.SaveChangesAsync();
        }

        return id;
    }
}
