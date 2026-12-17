using GreenDonut.Data;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// A draft version's preview (ADR012): a plan of each built level whose build the draft changes, against the real
/// state, which changes nothing.
/// </summary>
[TestClass]
public class DraftVersionPreviewTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;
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

    // Why: a preview only asks. If it touched the slot's desired state, the slot would read as drifted towards a version
    // nobody published; and a level the draft leaves alone would only plan what stands.
    [TestMethod]
    public async Task ADraftThatChangesASlot_PreviewsThatSlotAlone_AndChangesNothingThere()
    {
        // Given
        var built = await SeedBuiltAsync();
        var slotBefore = await SlotAsync(built);
        var draftId = await DraftAsync(built, region: "eu-west-2");

        // When
        var id = await PreviewAsync(built, draftId);

        // Then
        var preview = await PreviewWorkflowAsync(id);
        Assert.AreEqual(built.Scenario.Environment.ToRef(), preview.Subject);
        Assert.AreEqual(draftId, preview.DraftVersionRef.Id);
        Assert.IsNull(preview.FindGroup(Keys.Gate));

        var group = Assert.IsInstanceOfType<PreviewStepGroup>(preview.InstanceStepGroups.Single());
        Assert.AreEqual(InstanceType.Slot, group.Level);
        Assert.AreEqual(built.Scenario.SlotInstance.Id, group.RequireInstance().Id);
        Assert.AreSequenceEqual(
            [Keys.Resolve, Keys.Init, Keys.Plan, Keys.Policy], [.. group.Steps.Select(step => step.Key)]);

        var execution = (await VersionProvisions.GroupsAsync(_database, id)).Single();
        Assert.IsTrue(execution.HoldsInstance);
        Assert.AreEqual(slotBefore.ConcurrencyToken, (await SlotAsync(built)).ConcurrencyToken);
    }

    // Why: a new blueprint version changes the build of every level. Previewing only one would leave the other's change
    // unread until it was published.
    [TestMethod]
    public async Task ADraftOnAnotherBlueprintVersion_PreviewsEveryBuiltLevel()
    {
        // Given
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built, blueprintVersion: await PublishNextBlueprintVersionAsync(built));

        // When
        var id = await PreviewAsync(built, draftId);

        // Then
        Assert.AreSequenceEqual(
            ["foundation", $"slot-{built.Scenario.SlotName}"],
            [.. (await PreviewWorkflowAsync(id)).InstanceStepGroups.Select(group => group.Key)]);
    }

    // Why: a draft that builds what already stands would plan what is there and say nothing the impact analysis does not.
    [TestMethod]
    public async Task ADraftThatChangesNothingBuilt_IsRefused()
    {
        // Given
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => PreviewAsync(built, draftId));

        // Then
        Assert.Contains("changes nothing that is built", refused.Message);
    }

    // Why: a published version's changes are built by its provision. A preview of one would plan beside the build that
    // already applies it.
    [TestMethod]
    public async Task APublishedVersion_IsNotPreviewed()
    {
        var built = await SeedBuiltAsync();

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => PreviewAsync(built, built.VersionId));

        Assert.Contains("A preview asks what a draft would change", refused.Message);
    }

    // Why: a preview only asks. A verdict that would block an apply is recorded on the step; failing the preview for it
    // would hide what the plan found.
    [TestMethod]
    public async Task ThePolicyStep_RecordsWhatWouldBlockAnApply_AndNeverFailsThePreview()
    {
        // Given
        var built = await SeedBuiltAsync();
        await SeedOnPlanPolicyAsync(built.Scenario);
        var id = await PreviewAsync(built, await DraftAsync(built, region: "eu-west-2"));
        var executionId = (await VersionProvisions.GroupsAsync(_database, id)).Single().Id;

        await using (var writing = _database.NewContext())
        {
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;
            execution.CompleteStep(
                Keys.Resolve, new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), "slot-state")), null);
            execution.CompleteStep(Keys.Init, new InitReport(), null);
            execution.CompleteStep(Keys.Plan, new PlanReport(false, 0, 0, 0), null);
            await writing.SaveChangesAsync();
        }

        // When
        await using (var writing = _database.NewContext())
        {
            await new EvaluateInstancePolicyCommandHandler(
                    new GroupExecutionRepository(writing), new WorkflowRepository(writing), DeliveryScenario.PolicyCheck(writing),
                    DeliveryScenario.Approvers(writing), new TestPrincipal(null))
                .Handle(new EvaluateInstancePolicyCommand(executionId, Keys.Policy), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var judged = (await new GroupExecutionRepository(reading).GetAsync(executionId))!;
        var policy = judged.FindStep(Keys.Policy)!;
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.AreSequenceEqual([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy], report.Checkpoints);
        Assert.IsNull(report.Approvals);
        Assert.IsTrue(report.Blocks);
        Assert.IsTrue(judged.IsEnded);
    }

    // ── Read as a page reads them ──

    // Why: a preview is only worth its time if the update that follows plans what it showed. Set side by side level by
    // level, a reader sees at once that nothing else changed since.
    [TestMethod]
    public async Task APreviewAndTheUpdateOfItsVersion_AreSetSideBySide_AndAgreeWhereTheyPlannedTheSame()
    {
        // Given
        var (previewId, updateId) = await PreviewedAndUpdatedAsync(new PlanReport(true, 1, 0, 0));

        // When
        var compared = await ComparedAsync(previewId, updateId);

        // Then
        Assert.HasCount(2, compared);
        var comparison = compared[updateId];
        Assert.AreEqual(previewId, comparison.PreviewId);
        Assert.AreEqual(updateId, comparison.UpdateId);
        Assert.IsTrue(comparison.Matches);
        Assert.AreSequenceEqual(
            [InstanceType.Foundation, InstanceType.Slot], [.. comparison.Levels.Select(level => level.InstanceType)],
            "In the order they build.");
        var slot = comparison.Levels.Single(level => level.InstanceType == InstanceType.Slot);
        Assert.AreEqual(new ChangeCountsDto(1, 0, 0, true), slot.Preview);
        Assert.AreEqual(new ChangeCountsDto(1, 0, 0, true), slot.Update);
        var fromThePreview = compared[previewId];
        Assert.AreEqual((previewId, updateId, true), (fromThePreview.PreviewId, fromThePreview.UpdateId, fromThePreview.Matches));
    }

    [TestMethod]
    public async Task AnUpdateThatPlansOtherwiseThanItsPreview_SaysWhereTheyDiffer()
    {
        // Given
        var (previewId, updateId) = await PreviewedAndUpdatedAsync(new PlanReport(true, 0, 2, 0));

        // When
        var comparison = (await ComparedAsync(updateId))[updateId];

        // Then
        Assert.IsFalse(comparison.Matches);
        var slot = comparison.Levels.Single(level => level.InstanceType == InstanceType.Slot);
        Assert.IsFalse(slot.Matches);
        Assert.AreEqual(new ChangeCountsDto(0, 2, 0, true), slot.Preview);
        Assert.IsFalse(slot.ByResource, "Neither plan named its changes, so only their counts could be compared.");
    }

    // Why: two plans can count the same and change different things. Where both name every change, they are compared
    // resource by resource, so a reader sees what the update does that the preview never showed.
    [TestMethod]
    public async Task APreviewAndAnUpdateThatNameTheirChanges_AreComparedResourceByResource()
    {
        // Given
        var (previewId, updateId) = await PreviewedAndUpdatedAsync(
            new PlanReport(true, 1, 0, 0, Changes: [new PlannedChange("kubernetes_namespace.slot", ChangeAction.Create)]),
            new PlanReport(true, 1, 0, 1, Changes:
            [
                new PlannedChange("aws_iam_role.legacy", ChangeAction.Delete),
                new PlannedChange("kubernetes_namespace.slot", ChangeAction.Create)
            ]));

        // When
        var comparison = (await ComparedAsync(updateId))[updateId];

        // Then
        Assert.AreEqual(previewId, comparison.PreviewId);
        Assert.IsFalse(comparison.Matches);
        var slot = comparison.Levels.Single(level => level.InstanceType == InstanceType.Slot);
        Assert.AreEqual(new ChangeDifferenceDto("aws_iam_role.legacy", null, ChangeAction.Delete), slot.Differences.Single());
        Assert.IsTrue(slot.ByResource);
    }

    // Why: the publish sheet asks for a preview each time it opens. A second plan of the same draft would only say the
    // same again, and take a level's lock and a worker for it.
    [TestMethod]
    public async Task AskingAgain_ForTheDraftAsItIs_IsAnsweredWithThePreviewAlreadyAsked()
    {
        // Given
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built, region: "eu-west-2");
        var first = await PreviewAsync(built, draftId);

        // When
        var whilePlanning = await PreviewAsync(built, draftId);
        await PlanAsync(first, new PlanReport(true, 0, 1, 0));
        var oncePlanned = await PreviewAsync(built, draftId);

        // Then
        Assert.AreEqual(first, whilePlanning);
        Assert.AreEqual(first, oncePlanned);
        Assert.AreEqual(1, (await ActivityAsync(built.EnvironmentId, "DraftVersionPreview")).TotalCount);
    }

    // Why: a preview answers for the draft as it was when it was made. Once the draft changes, it answers for a draft that
    // is gone, so it says so and the next ask plans again; a change that leaves the content as it was does not.
    [TestMethod]
    public async Task AChangeToTheDraft_MakesItsPreviewOutOfDate_AndTheNextAskPlansAgain()
    {
        // Given
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built, region: "eu-west-2");
        var first = await PreviewAsync(built, draftId);
        await PlanAsync(first, new PlanReport(true, 0, 1, 0));

        // When
        await AmendDraftAsync(built, draftId, (environment, actorId) => environment.UpdateDraftNotes(draftId, "notes only", actorId));
        var afterNotes = await ImpactAsync(built, draftId);
        await AmendDraftAsync(built, draftId, (environment, actorId) => environment.SetDraftSlot(
            draftId, built.Scenario.SlotName, new SlotDefinition(built.Scenario.SlotName, [SlotDimension.Parse("region=eu-west-3")]), actorId));
        var afterSlot = await ImpactAsync(built, draftId);
        var second = await PreviewAsync(built, draftId);

        // Then
        Assert.AreEqual(new DraftPreviewModel(first, IsCurrent: true, IsPlanning: false), afterNotes.Preview);
        Assert.AreEqual(new DraftPreviewModel(first, IsCurrent: false, IsPlanning: false), afterSlot.Preview);
        Assert.AreNotEqual(first, second);
    }

    // Why: in the AKS test the publish sheet showed a preview planned before the environment was torn down, as if it
    // were the plan the publish would run. A preview planned against a state that has since changed is stale: it says
    // since when and why, and the next ask plans again.
    [TestMethod]
    public async Task AnApplyAfterAPreviewPlanned_MakesItStale_AndTheNextAskPlansAgain()
    {
        // Given
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built, region: "eu-west-2");
        var first = await PreviewAsync(built, draftId);
        await PlanAsync(first, new PlanReport(true, 0, 1, 0));

        // When: the foundation is applied again, as a provision does
        DateTimeOffset appliedAt;

        await using (var writing = _database.NewContext())
        {
            var foundation = (await new EnvironmentInstanceRepository(writing).GetFoundationAsync(built.EnvironmentId))!;
            appliedAt = DateTimeOffset.UtcNow;
            foundation.RecordDeployment(
                foundation.Deployment! with
                {
                    MadeBy = EntityRef.To(Domain.Aggregates.Automation.AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()),
                    DeployedAt = appliedAt
                },
                rollsBack: false, built.Scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        var impact = await ImpactAsync(built, draftId);
        var second = await PreviewAsync(built, draftId);

        // Then
        Assert.IsFalse(impact.Preview!.IsCurrent);
        Assert.IsLessThan(TimeSpan.FromMilliseconds(1), (impact.Preview.StaleSince!.Value - appliedAt).Duration());
        StringAssert.StartsWith(impact.Preview.StaleReason, "The foundation was built after this preview started to plan");
        Assert.AreNotEqual(first, second);
    }

    // Why: in the AKS test a publish over a torn-down environment said nothing of building nothing, and the way back was
    // a Recreate per slot. The impact says so before publishing, and Publish and rebuild asks for the torn-down slots
    // in the same save, so the version's own provision builds them with the foundation.
    [TestMethod]
    public async Task OverATornDownEnvironment_TheImpactSaysPublishingBuildsNothing_AndPublishAndRebuildBringsTheSlotsBack()
    {
        // Given
        var built = await SeedBuiltAsync();
        await TearDownLevelsAsync(built);
        var draftId = await DraftAsync(built, region: "eu-west-2");

        // When
        var impact = await ImpactAsync(built, draftId);
        await PublishAndRebuildAsync(built, draftId);

        // Then
        Assert.AreSequenceEqual([built.Scenario.SlotName], [.. impact.Rebuild!.SlotNames]);
        Assert.IsNull(impact.Rebuild.Refusal);
        Assert.IsNotNull(impact.Rebuild.TornDownAt);
        Assert.AreEqual("The environment is torn down", impact.Findings.Single(finding => finding.Area == "slots").Headline);
        StringAssert.StartsWith(impact.Foundation.Detail, "Torn down");

        var slot = await SlotAsync(built);
        Assert.AreEqual(InstanceLifecycle.Pending, slot.Lifecycle);
        Assert.AreEqual(draftId, slot.Desired.EnvironmentVersionRef.Id);
    }

    // Why: Publish and rebuild over an environment that stands would rebuild nothing a teardown took; it is refused
    // rather than quietly publishing alone.
    [TestMethod]
    public async Task PublishAndRebuild_OverAnEnvironmentThatStands_IsRefused()
    {
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built, region: "eu-west-2");

        Assert.IsNull((await ImpactAsync(built, draftId)).Rebuild);
        StringAssert.Contains(await RefusalAsync(() => PublishAndRebuildAsync(built, draftId)), "is not torn down");
    }

    // Why: a preview that went on planning a draft that changed under it would answer for nothing, and a version
    // published meanwhile would be one nobody saw planned. The draft is held until the preview plans or is cancelled.
    [TestMethod]
    public async Task WhileAPreviewPlans_ChangingPublishingOrDiscardingTheDraft_IsRefused_AndCancellingItStopsIt()
    {
        // Given
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built, region: "eu-west-2");
        var previewId = await PreviewAsync(built, draftId);

        // When
        var changing = await RefusalAsync(() => AmendThroughCommandAsync(built, draftId));
        var publishing = await RefusalAsync(() => PublishThroughCommandAsync(built, draftId));
        var discarding = await RefusalAsync(() => DiscardThroughCommandAsync(built, draftId));
        await CancelAsync(built, previewId);

        // Then
        StringAssert.Contains(changing, "still planning");
        StringAssert.Contains(changing, "before changing it");
        StringAssert.Contains(publishing, "before publishing it");
        StringAssert.Contains(discarding, "before discarding it");
        Assert.IsTrue((await VersionProvisions.GroupsAsync(_database, previewId)).All(group => group.IsEnded || group.CancelRequestedAt is not null));
    }

    // Why: the publish sheet offers a preview only where the request would make one, and draws a row for the foundation
    // beside the slots; both are the server's to say, so the sheet never offers what would be refused.
    [TestMethod]
    public async Task TheImpact_SaysWhichLevelsAPreviewPlans_OrWhyItPlansNone()
    {
        // Given
        var built = await SeedBuiltAsync();
        var changed = await DraftAsync(built, region: "eu-west-2");

        // When
        var impact = await ImpactAsync(built, changed);

        // Then
        Assert.AreSequenceEqual([new PreviewLevelModel(InstanceType.Slot, built.Scenario.SlotName)], [.. impact.PreviewLevels]);
        Assert.IsNull(impact.PreviewRefusal);
        Assert.AreEqual(LevelConsequence.Unchanged, impact.Foundation.Consequence);
        Assert.IsTrue(impact.Foundation.IsRealised);
        Assert.IsNull(impact.Preview);

        // And a draft that changes nothing built
        await using (var writing = _database.NewContext())
        {
            var environment = await writing.Environments.Include(candidate => candidate.Versions)
                .SingleAsync(candidate => candidate.Id == built.EnvironmentId);
            environment.DiscardDraftVersion(changed, built.Scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        var unchanged = await ImpactAsync(built, await DraftAsync(built));
        Assert.IsEmpty(unchanged.PreviewLevels);
        StringAssert.Contains(unchanged.PreviewRefusal, "changes nothing that is built");
    }

    [TestMethod]
    public async Task AnEnvironmentsActivity_ListsItsUpdatesAndPreviews_NewestFirst_WithWhatEachPlans()
    {
        // Given
        var built = await SeedBuiltAsync();
        var previewId = await PreviewAsync(built, await DraftAsync(built, region: "eu-west-2"));

        // When
        var listed = await ActivityAsync(built.EnvironmentId);
        var drains = await ActivityAsync(built.EnvironmentId, "Drain");

        // Then
        Assert.AreEqual(2, listed.TotalCount);
        Assert.AreEqual(previewId, listed.Items[0].Id);
        Assert.AreEqual("Preview of 3.0.0", listed.Items[0].Title);
        Assert.IsNull(listed.Items[0].Changes, "Nothing is planned yet, which is not the same as no changes.");
        Assert.AreEqual("Apply 2.0.0", listed.Items[1].Title);
        Assert.AreEqual(built.VersionId, listed.Items[1].VersionId);
        Assert.AreEqual(new ChangeCountsDto(2, 0, 0, true), listed.Items[1].Changes);
        Assert.AreEqual(0, drains.TotalCount);
    }

    /// <summary>
    /// A draft previewed with <paramref name="previewPlan"/> at its slot, then published and built by its own provision,
    /// whose slot plans <paramref name="updatePlan"/>, or one thing to add.
    /// </summary>
    private async Task<(Guid PreviewId, Guid UpdateId)> PreviewedAndUpdatedAsync(PlanReport previewPlan, PlanReport? updatePlan = null)
    {
        var built = await SeedBuiltAsync();
        var draftId = await DraftAsync(built, region: "eu-west-2");
        var previewId = await PreviewAsync(built, draftId);
        var previewGroup = (await VersionProvisions.GroupsAsync(_database, previewId)).Single().Id;

        await using (var writing = _database.NewContext())
        {
            var execution = (await new GroupExecutionRepository(writing).GetAsync(previewGroup))!;
            execution.CompleteStep(
                Keys.Resolve, new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), "slot-state")), null);
            execution.CompleteStep(Keys.Init, new InitReport(), null);
            execution.CompleteStep(Keys.Plan, previewPlan, null);
            execution.CompleteStep(
                Keys.Policy, new EvaluatePolicyReport([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy], []), null);
            await writing.SaveChangesAsync();
        }

        // The preview holds the slot while it plans: the update's turn comes once it has ended.
        await VersionProvisions.AdvanceAsync(_database, previewId);

        await using (var writing = _database.NewContext())
        {
            var environment = await writing.Environments
                .Include(candidate => candidate.Versions)
                .SingleAsync(candidate => candidate.Id == built.EnvironmentId);
            environment.PublishVersion(draftId, built.Scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        var updateId = await VersionProvisions.ProvisionAsync(_database, built.EnvironmentId, draftId);
        await VersionProvisions.BuildAsync(
            _database, _transcripts.Store(), updateId, $"slot-{built.Scenario.SlotName}", """{"namespace":"seeded"}""", updatePlan);

        return (previewId, updateId);
    }

    private async Task<IReadOnlyDictionary<Guid, PreviewComparisonDto>> ComparedAsync(params Guid[] ids)
    {
        await using var reading = _database.NewContext();

        return await new ListPreviewComparisonsQueryHandler(new WorkflowRepository(reading), new GroupExecutionRepository(reading))
            .Handle(new ListPreviewComparisonsQuery(ids), CancellationToken.None);
    }

    private async Task<Page<WorkflowSummaryDto>> ActivityAsync(Guid subjectId, params string[] types)
    {
        await using var reading = _database.NewContext();

        return await new ListActivityQueryHandler(new WorkflowReadStore(reading), new WorkflowRepository(reading), DeliveryScenario.Details(reading), DeliveryScenario.ActivitySubjects(reading))
            .Handle(new ListActivityQuery(new ListActivityFilter(subjectId, types), Everything), CancellationToken.None);
    }

    // ── Fixture ──

    private sealed record Built(DeliveryScenario Scenario, BlueprintVersion BlueprintVersion, Guid VersionId)
    {
        public Guid EnvironmentId => Scenario.Environment.Id;
    }

    /// <summary>
    /// The shared scenario, republished over a landing zone with a slot level of its own, and built: its foundation and
    /// its slot each stand as that version asks.
    /// </summary>
    private async Task<Built> SeedBuiltAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var context = _database.Context;

        var blueprint = TestData.EnvironmentBlueprint(scenario.OwnerId, scenario.ActorId, "aws-landing-zone");
        var version = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, "seeded", scenario.ActorId,
            new BlueprintComposition(new TerraformTool(TestData.Source()), []));

        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();

        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:" + new string('b', 64), DateTimeOffset.UtcNow);

        var environment = await context.Environments.FindAsync(scenario.Environment.Id)
            ?? throw new InvalidOperationException("The seeded environment vanished.");

        var published = environment.PublishNewVersion(
            versionTag: "2.0.0",
            blueprintVersionRef: EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id),
            targets: Hosting.On(scenario.ExecutionTarget.ToRef()),
            requiredCapabilities: null,
            allowsCrossTargetSlots: false,
            slots: [new SlotDefinition(scenario.SlotName, [SlotDimension.Parse("region=eu-west-1")])],
            declaredOutputs: null,
            inputValues: null,
            description: "builds its own landing zone",
            publishedByUserId: scenario.ActorId);

        await context.SaveChangesAsync();

        var provisionId = await VersionProvisions.ProvisionAsync(_database, scenario.Environment.Id, published.Id);
        var store = _transcripts.Store();

        await VersionProvisions.BuildAsync(_database, store, provisionId, "foundation", """{"cluster_name":"seeded"}""");
        await VersionProvisions.BuildAsync(
            _database, store, provisionId, $"slot-{scenario.SlotName}", """{"namespace":"seeded"}""");

        return new Built(scenario, version, published.Id);
    }

    /// <summary>A draft over the same landing zone, changing only what the test names.</summary>
    private async Task<Guid> DraftAsync(Built built, string region = "eu-west-1", BlueprintVersion? blueprintVersion = null)
    {
        await using var writing = _database.NewContext();

        var environment = await writing.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == built.EnvironmentId);

        var draft = environment.DraftNewVersion(
            versionTag: "3.0.0",
            blueprintVersionRef: EntityRef.To(
                InfrastructureEntityTypes.BlueprintVersion, (blueprintVersion ?? built.BlueprintVersion).Id),
            targets: environment.EffectiveVersion!.Targets,
            requiredCapabilities: null,
            allowsCrossTargetSlots: false,
            slots: [new SlotDefinition(built.Scenario.SlotName, [SlotDimension.Parse($"region={region}")])],
            declaredOutputs: null,
            inputValues: null,
            description: "drafted",
            createdByUserId: built.Scenario.ActorId);

        await writing.SaveChangesAsync();
        return draft.Id;
    }

    /// <summary>A second version of the landing zone, published and available.</summary>
    private async Task<BlueprintVersion> PublishNextBlueprintVersionAsync(Built built)
    {
        await using var writing = _database.NewContext();

        var blueprint = (EnvironmentBlueprint)await writing.Blueprints
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == built.BlueprintVersion.BlueprintId);

        var next = blueprint.PublishNewVersion(
            "1.1.0", TestData.Source(), null, null, null, null, "next", built.Scenario.ActorId,
            new BlueprintComposition(new TerraformTool(TestData.Source()), []));
        await writing.SaveChangesAsync();

        blueprint.RecordVersionAvailability(
            next.Id, BlueprintVersionAvailability.Available, null, "sha256:" + new string('c', 64), DateTimeOffset.UtcNow);
        await writing.SaveChangesAsync();

        return next;
    }

    private async Task<Guid> PreviewAsync(Built built, Guid versionId)
    {
        await using var writing = _database.NewContext();

        var id = await new PreviewDraftVersionCommandHandler(
                VersionProvisions.Starter(writing),
                new WorkflowRepository(writing),
                new EnvironmentInstanceRepository(writing),
                new EnvironmentRepository(writing),
                new BlueprintRepository(writing),
                new TestPrincipal(built.Scenario.ActorId),
                new TestOwnershipGuard())
            .Handle(new PreviewDraftVersionCommand(built.EnvironmentId, versionId), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    /// <summary>The preview's one group plans <paramref name="plan"/> and ends, and with it the preview.</summary>
    private async Task PlanAsync(Guid previewId, PlanReport plan)
    {
        var group = (await VersionProvisions.GroupsAsync(_database, previewId)).Single().Id;

        await using (var writing = _database.NewContext())
        {
            var execution = (await new GroupExecutionRepository(writing).GetAsync(group))!;
            execution.CompleteStep(
                Keys.Resolve, new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), "slot-state")), null);
            execution.CompleteStep(Keys.Init, new InitReport(), null);
            execution.CompleteStep(Keys.Plan, plan, null);
            execution.CompleteStep(
                Keys.Policy, new EvaluatePolicyReport([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy], []), null);
            await writing.SaveChangesAsync();
        }

        await VersionProvisions.AdvanceAsync(_database, previewId);
    }

    private async Task AmendDraftAsync(Built built, Guid draftId, Func<Domain.Aggregates.Delivery.Environments.Environment, Guid, EnvironmentVersion> change)
    {
        await using var writing = _database.NewContext();

        var environment = await writing.Environments.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == built.EnvironmentId);
        change(environment, built.Scenario.ActorId);
        await writing.SaveChangesAsync();
    }

    private async Task<EnvironmentImpactModel> ImpactAsync(Built built, Guid versionId)
    {
        await using var reading = _database.NewContext();

        return await new AnalyseEnvironmentVersionImpactQueryHandler(
                new EnvironmentRepository(reading),
                new EnvironmentInstanceRepository(reading),
                new WorkloadInstanceRepository(reading),
                new BlueprintRepository(reading),
                new WorkflowRepository(reading),
                new TestOwnershipGuard())
            .Handle(new AnalyseEnvironmentVersionImpactQuery(built.EnvironmentId, versionId), CancellationToken.None);
    }

    private async Task AmendThroughCommandAsync(Built built, Guid draftId)
    {
        await using var writing = _database.NewContext();

        await new SetEnvironmentDraftNotesCommandHandler(
                new EnvironmentRepository(writing), new WorkflowRepository(writing),
                new TestPrincipal(built.Scenario.ActorId), new TestOwnershipGuard())
            .Handle(new SetEnvironmentDraftNotesCommand(built.EnvironmentId, draftId, "changed"), CancellationToken.None);
    }

    private async Task PublishThroughCommandAsync(Built built, Guid draftId)
    {
        await using var writing = _database.NewContext();

        await new PublishEnvironmentDraftCommandHandler(
                new EnvironmentRepository(writing), new WorkflowRepository(writing), new WorkloadInstanceRepository(writing),
                new EnvironmentInstanceRepository(writing), new BlueprintRepository(writing),
                new ExecutionTargetRepository(writing),
                new TestPrincipal(built.Scenario.ActorId), new TestOwnershipGuard())
            .Handle(new PublishEnvironmentDraftCommand(built.EnvironmentId, draftId), CancellationToken.None);
    }

    private async Task PublishAndRebuildAsync(Built built, Guid draftId)
    {
        await using var writing = _database.NewContext();

        await new PublishEnvironmentDraftCommandHandler(
                new EnvironmentRepository(writing), new WorkflowRepository(writing), new WorkloadInstanceRepository(writing),
                new EnvironmentInstanceRepository(writing), new BlueprintRepository(writing),
                new ExecutionTargetRepository(writing),
                new TestPrincipal(built.Scenario.ActorId), new TestOwnershipGuard())
            .Handle(new PublishEnvironmentDraftCommand(built.EnvironmentId, draftId, Rebuild: true), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    /// <summary>Ends the slot and then the foundation, as an environment's teardown does once each is destroyed.</summary>
    private async Task TearDownLevelsAsync(Built built)
    {
        await using var writing = _database.NewContext();

        var instances = new EnvironmentInstanceRepository(writing);
        var slot = (await instances.GetAsync(built.Scenario.SlotInstance.Id))!;
        var foundation = (await instances.GetFoundationAsync(built.EnvironmentId))!;
        var endedBy = EntityRef.To(Domain.Aggregates.Automation.AutomationEntityTypes.GroupExecution, Guid.CreateVersion7());

        slot.Decommission(endedBy, DateTimeOffset.UtcNow, built.Scenario.ActorId);
        slot.StartTerminating(built.Scenario.ActorId);
        slot.CompleteTermination(built.Scenario.ActorId);
        foundation.Decommission(endedBy, DateTimeOffset.UtcNow, built.Scenario.ActorId);
        foundation.StartTerminating(built.Scenario.ActorId);
        foundation.CompleteTermination(built.Scenario.ActorId);

        await writing.SaveChangesAsync();
    }

    private async Task DiscardThroughCommandAsync(Built built, Guid draftId)
    {
        await using var writing = _database.NewContext();

        await new DiscardEnvironmentDraftCommandHandler(
                new EnvironmentRepository(writing), new WorkflowRepository(writing),
                new TestPrincipal(built.Scenario.ActorId), new TestOwnershipGuard())
            .Handle(new DiscardEnvironmentDraftCommand(built.EnvironmentId, draftId), CancellationToken.None);
    }

    private async Task CancelAsync(Built built, Guid previewId)
    {
        await using var writing = _database.NewContext();

        await new CancelDraftVersionPreviewCommandHandler(
                new WorkflowRepository(writing), new GroupExecutionRepository(writing), new EnvironmentRepository(writing),
                new TestPrincipal(built.Scenario.ActorId), new TestOwnershipGuard())
            .Handle(new CancelDraftVersionPreviewCommand(previewId), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    /// <summary>The refusal an act meets, as it would reach a person; fails where it is not refused.</summary>
    private static async Task<string> RefusalAsync(Func<Task> act)
    {
        try
        {
            await act();
        }
        catch (OrchestratorDomainException refused)
        {
            return refused.Message;
        }

        Assert.Fail("It was not refused.");
        return string.Empty;
    }

    private async Task<DraftVersionPreviewWorkflow> PreviewWorkflowAsync(Guid id)
    {
        await using var reading = _database.NewContext();

        return (DraftVersionPreviewWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
    }

    private async Task<SlotInstance> SlotAsync(Built built)
    {
        await using var reading = _database.NewContext();

        return (await new EnvironmentInstanceRepository(reading).GetAsync(built.Scenario.SlotInstance.Id))!;
    }

    /// <summary>A on-plan policy that blocks every Terraform plan.</summary>
    private async Task SeedOnPlanPolicyAsync(DeliveryScenario scenario)
    {
        var policy = TestData.Policy(scenario.OwnerId, scenario.ActorId, "charts-only", PolicyCategory.ReleaseGuard);
        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.OnPlan,
            [PolicyRule.Equals(PolicyFact.InstanceTool, "helm", "Only charts are applied here.")],
            null, null, scenario.ActorId);

        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();
    }
}
