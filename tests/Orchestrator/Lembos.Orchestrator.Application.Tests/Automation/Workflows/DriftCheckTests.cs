using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.ReadStores.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// A drift check asks whether what stands at a placement is still what its tool left there (ADR005): asked by a person,
/// resolved against what stands, and what the tool found kept on the placement, which reads drifted while it stands.
/// </summary>
[TestClass]
public class DriftCheckTests
{
    private const string Applied = """{"size":"small"}""";

    private OrchestratorDatabase _database = null!;
    private TranscriptFolder _transcripts = null!;
    private TranscriptStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _transcripts = new TranscriptFolder();
        _store = _transcripts.Store();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _database.Dispose();
        _transcripts.Dispose();
    }

    /// <summary>The scenario's placement, live, with what a module built standing there.</summary>
    private async Task<Deployment> StandAsync(DeliveryScenario scenario, BlueprintToolType tool = BlueprintToolType.Terraform)
    {
        await using var writing = _database.NewContext();
        var placement = await writing.WorkloadInstances.SingleAsync(instance => instance.Id == scenario.Placement.Id);

        placement.RecordObservedState(
            new ObservedState(
                placement.Desired.BlueprintVersionRef, placement.Desired.ArtifactRef, null, HealthStatus.Healthy, "execution-agent"),
            DateTimeOffset.UtcNow);

        ToolContext context = tool == BlueprintToolType.Helm
            ? new HelmContext("checkout", "default")
            : new TerraformContext(new PlatformState(), "standing-state");

        var standing = new Deployment(
            EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
            placement.Desired.BlueprintVersionRef, tool, context, scenario.ExecutionTarget.ToRef(), placement.Desired.ArtifactRef,
            null, null, null, [], InputsJson: Applied);

        placement.RecordDeployment(standing, rollsBack: false, null);
        await writing.SaveChangesAsync();

        return standing;
    }

    private static RequestDriftCheckCommandHandler Request(OrchestratorDbContext context, DeliveryScenario scenario) =>
        new(new WorkloadInstanceRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new InstanceWorkflowStarter(
                new WorkflowRepository(context), new GroupExecutionRepository(context), DeliveryScenario.PolicyCheck(context)),
            new TestPrincipal(scenario.ActorId),
            new TestOwnershipGuard());

    private async Task<Guid> RequestAsync(DeliveryScenario scenario)
    {
        await using var writing = _database.NewContext();

        var id = await Request(writing, scenario).Handle(new RequestDriftCheckCommand(scenario.Placement.Id), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    private async Task<GroupExecution> GroupOfAsync(Guid workflowId)
    {
        await using var reading = _database.NewContext();
        return (await new GroupExecutionRepository(reading).ListForAttemptAsync(workflowId, 1)).Single();
    }

    private async Task ResolveAsync(Guid groupExecutionId)
    {
        await using var writing = _database.NewContext();

        await new ResolveInstanceConfigurationCommandHandler(
                new GroupExecutionRepository(writing), new WorkflowRepository(writing), new EnvironmentRepository(writing),
                new EnvironmentInstanceRepository(writing), new WorkloadInstanceRepository(writing), new ComponentRepository(writing),
                new ResourceRepository(writing), new BlueprintRepository(writing), new ExecutionTargetRepository(writing),
                new ArtifactRepository(writing), DeliveryScenario.Inputs(writing), new TestPrincipal(null))
            .Handle(new ResolveInstanceConfigurationCommand(groupExecutionId, InstanceWorkflow.Keys.Resolve), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    /// <summary>The check's steps before its question, done as the worker does them.</summary>
    private async Task PrepareAsync(Guid groupExecutionId)
    {
        await ResolveAsync(groupExecutionId);

        await using var writing = _database.NewContext();

        await new CompleteWorkflowStepCommandHandler(
                new GroupExecutionRepository(writing), new WorkflowRepository(writing), new StepTranscriptRecorder(_store),
                new TestPrincipal(null))
            .Handle(new CompleteWorkflowStepCommand(groupExecutionId, InstanceWorkflow.Keys.Init), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task RecordAsync(Guid groupExecutionId, params DriftedResourceInput[] drifted) =>
        await RecordAsync(groupExecutionId, drifted, unchanged: []);

    private async Task RecordAsync(
        Guid groupExecutionId, IReadOnlyList<DriftedResourceInput> drifted, IReadOnlyList<UnchangedResourceInput> unchanged)
    {
        await using var writing = _database.NewContext();

        await new RecordDriftCommandHandler(
                new GroupExecutionRepository(writing), new WorkflowRepository(writing), new WorkloadInstanceRepository(writing),
                new StepTranscriptRecorder(_store), new TestPrincipal(null))
            .Handle(
                new RecordDriftCommand(groupExecutionId, InstanceWorkflow.Keys.Drift, drifted, Unchanged: unchanged),
                CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task<InstanceDriftDto> DriftAsync(DeliveryScenario scenario)
    {
        await using var reading = _database.NewContext();

        return (await new GetWorkloadInstanceDriftQueryHandler(
                new WorkloadInstanceRepository(reading), new GroupExecutionRepository(reading), DeliveryScenario.Inputs(reading),
                new BlueprintRepository(reading))
            .Handle(new GetWorkloadInstanceDriftQuery(scenario.Placement.Id), CancellationToken.None))!;
    }

    // ── Retention ──

    /// <summary>A whole drift check at the scenario's placement: asked, prepared, and what it found recorded.</summary>
    private async Task<Guid> CheckAsync(DeliveryScenario scenario, params DriftedResourceInput[] drifted)
    {
        var group = await GroupOfAsync(await RequestAsync(scenario));
        await PrepareAsync(group.Id);
        await RecordAsync(group.Id, drifted);
        return group.WorkflowId;
    }

    private static DriftCheckHistory History(OrchestratorDbContext context) =>
        new(new GroupExecutionReadStore(context), new AuditLogReadStore(context), new WorkloadInstanceRepository(context));

    private async Task<IReadOnlyList<Guid>> PastRetentionAsync()
    {
        await using var reading = _database.NewContext();
        return await new ListDriftChecksPastRetentionQueryHandler(History(reading))
            .Handle(new ListDriftChecksPastRetentionQuery(), CancellationToken.None);
    }

    private async Task<int> ForgetAsync(IReadOnlyList<Guid> checks)
    {
        await using var writing = _database.NewContext();

        var removed = await new ForgetDriftChecksCommandHandler(
                new WorkflowRepository(writing), new GroupExecutionRepository(writing), _store, History(writing))
            .Handle(new ForgetDriftChecksCommand(checks), CancellationToken.None);

        await writing.SaveChangesAsync();
        return removed;
    }

    private async Task<RemovedWorkflowDto?> RemovedAsync(Guid workflowId)
    {
        await using var reading = _database.NewContext();
        return await new GetRemovedWorkflowQueryHandler(new WorkflowRepository(reading), new AuditLogReadStore(reading))
            .Handle(new GetRemovedWorkflowQuery(workflowId), CancellationToken.None);
    }

    // Why: the sweep checks an instance every few hours, and a check that found what the one before it found tells
    // nobody anything. Kept, they would fill its Activity; the latest three, and the check that told of the drift, stay.
    [TestMethod]
    public async Task RepeatedChecks_PastTheLatestThree_AreRemoved_AndTheOneThatToldOfDriftStays()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var drift = new DriftedResourceInput("aws_s3_bucket.this", "Changed", ["acl"]);
        List<Guid> checks = [];

        for (var check = 0; check < 6; check++)
            checks.Add(await CheckAsync(scenario, drift));

        // When
        var due = await PastRetentionAsync();
        var removed = await ForgetAsync(due);

        // Then
        Assert.AreSequenceEqual([checks[1], checks[2]], due.ToList());
        Assert.AreEqual(2, removed);
        Assert.IsEmpty(await PastRetentionAsync());

        await using var reading = _database.NewContext();
        var workflows = new WorkflowRepository(reading);
        Assert.IsNotNull(await workflows.GetAsync(checks[0]));
        Assert.IsNull(await workflows.GetAsync(checks[1]));
        Assert.IsNotNull(await workflows.GetAsync(checks[5]));
        Assert.IsEmpty(await reading.GroupExecutions.Where(execution => execution.WorkflowId == checks[1]).ToListAsync());
    }

    // Why: the rule is the Orchestrator's. Asked to remove a check it keeps — the latest, or the one that told of drift —
    // the sweep must remove nothing, so a stale or wrong list cannot break a link somebody was sent.
    [TestMethod]
    public async Task AskingToRemoveACheckTheRuleKeeps_RemovesNothing()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var drift = new DriftedResourceInput("aws_s3_bucket.this", "Changed", ["acl"]);
        List<Guid> checks = [];

        for (var check = 0; check < 5; check++)
            checks.Add(await CheckAsync(scenario, drift));

        // When
        var removed = await ForgetAsync([checks[0], checks[4]]);

        // Then
        Assert.AreEqual(0, removed);
    }

    // Why: a notification or a webhook can lead to a check retention removed. "Not found" would read as a wrong link;
    // the trail still says it was there, so the page says it was removed, and why.
    [TestMethod]
    public async Task ARemovedCheck_ReadsAsRemoved_WithWhy()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        List<Guid> checks = [];

        for (var check = 0; check < 4; check++)
            checks.Add(await CheckAsync(scenario));

        await ForgetAsync(await PastRetentionAsync());

        // When
        var removed = await RemovedAsync(checks[0]);

        // Then
        Assert.IsNotNull(removed);
        Assert.AreEqual(WorkflowType.DriftCheck, removed.Type);
        Assert.AreEqual(DriftCheckRetention.Why, removed.Why);
        Assert.IsNull(await RemovedAsync(checks[3]));
        Assert.IsNull(await RemovedAsync(Guid.CreateVersion7()));
    }

    // Why: a workflow and its groups have no page of their own. The audit log links what it records about them to their
    // subject's Activity, with the workflow open — found from the group execution where an entry's payload does not
    // say whose it is — or the reader has an entry that leads nowhere.
    [TestMethod]
    public async Task AuditEntriesOfAWorkflowAndItsGroup_OpenItOnItsSubjectsActivity()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var group = await GroupOfAsync(await RequestAsync(scenario));

        await using (var writing = _database.NewContext())
        {
            // As an approval recorded writes it: about the group, saying nothing of whose it is.
            writing.AuditLog.Add(new Domain.Aggregates.Governance.AuditLogs.AuditLog(
                group.Id, AutomationEntityTypes.GroupExecution, "step-approval-recorded", null, null, payload: "{}"));
            await writing.SaveChangesAsync();
        }

        // When
        await using var reading = _database.NewContext();
        var entries = (await new ListAuditLogQueryHandler(
                new AuditLogReadStore(reading),
                new AuditedWorkflows(new GroupExecutionReadStore(reading), new BlueprintRepository(reading)))
            .Handle(new ListAuditLogQuery(new ListAuditLogFilter(), new PagingArguments(50)), CancellationToken.None)).Items;

        // Then
        var made = entries.Single(entry => entry.EventName == "workflow-created" && entry.EntityId == group.WorkflowId);
        Assert.AreEqual(group.WorkflowId, made.Workflow!.WorkflowId);
        Assert.AreEqual(group.Subject.Id, made.Workflow.SubjectId);
        Assert.AreEqual(group.Subject.Type, made.Workflow.SubjectType);

        var approval = entries.Single(entry => entry.EventName == "step-approval-recorded");
        Assert.AreEqual(group.WorkflowId, approval.Workflow!.WorkflowId);
        Assert.AreEqual(group.GroupKey, approval.Workflow.GroupKey);
        Assert.AreEqual(1, approval.Workflow.Attempt);
    }

    // ── The sweep ──

    private static readonly TimeSpan SixHours = TimeSpan.FromHours(6);

    private async Task<IReadOnlyList<DriftCheckDueDto>> DueAsync(TimeSpan interval)
    {
        await using var reading = _database.NewContext();

        return await new ListDriftChecksDueQueryHandler(
                new WorkloadInstanceRepository(reading), new GroupExecutionRepository(reading), new DriftCheckInterval(interval),
                TimeProvider.System)
            .Handle(new ListDriftChecksDueQuery(), CancellationToken.None);
    }

    private async Task<Guid?> StartDueAsync(DeliveryScenario scenario, TimeSpan interval)
    {
        await using var writing = _database.NewContext();

        var id = await new StartDueDriftCheckCommandHandler(
                new WorkloadInstanceRepository(writing), new ComponentRepository(writing), new ResourceRepository(writing),
                new InstanceWorkflowStarter(
                    new WorkflowRepository(writing), new GroupExecutionRepository(writing), DeliveryScenario.PolicyCheck(writing)),
                new DriftCheckInterval(interval), TimeProvider.System, new TestPrincipal(scenario.ActorId))
            .Handle(new StartDueDriftCheckCommand(scenario.Placement.Id), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    // Why: the sweep checks what stands everywhere without anybody asking. A placement never checked is due at once, and
    // one the sweep has just started a check at holds it, so it is not listed again while the check runs.
    [TestMethod]
    public async Task APlacementNeverChecked_IsDue_AndTheCheckStartedThereHoldsIt()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);

        // When
        var due = await DueAsync(SixHours);
        var started = await StartDueAsync(scenario, SixHours);

        // Then
        Assert.AreEqual(scenario.Placement.Id, due.Single().InstanceId);
        Assert.IsNull(due.Single().LastCheckedAt);
        Assert.IsNotNull(started);
        Assert.IsTrue((await GroupOfAsync(started.Value)).HoldsInstance);
        Assert.IsEmpty(await DueAsync(SixHours));
    }

    // Why: the worker retries a call it did not hear the answer to (ADR007). Asked again, the sweep must start nothing a
    // second time — the first check holds the placement, or has already found what it found.
    [TestMethod]
    public async Task ADueCheckAskedForTwice_StartsOnce()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var first = await StartDueAsync(scenario, SixHours);

        // When
        var second = await StartDueAsync(scenario, SixHours);

        // Then
        Assert.IsNotNull(first);
        Assert.IsNull(second);
    }

    // Why: a zero interval turns the sweep off. A placement must then never be checked on a schedule, even if the
    // Worker's schedule was left registered from before.
    [TestMethod]
    public async Task WithTheSweepOff_NothingIsDue_AndNothingStarts()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);

        // When
        var due = await DueAsync(TimeSpan.Zero);
        var started = await StartDueAsync(scenario, TimeSpan.Zero);

        // Then
        Assert.IsEmpty(due);
        Assert.IsNull(started);
    }

    // Why: a drift check is a question about what stands, listed with its subject's work. It waits for nobody and is
    // judged by no policy, so its one group is reached at once and holds the placement while it reads the state.
    [TestMethod]
    public async Task AskingForADriftCheck_MakesOneOfTheSubject_ReachedAtOnceAndHoldingThePlacement()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var standing = await StandAsync(scenario);

        // When
        var id = await RequestAsync(scenario);

        // Then
        await using var reading = _database.NewContext();
        var check = (DriftCheckWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        var group = await GroupOfAsync(id);

        Assert.AreEqual(scenario.Component.ToRef(), check.Subject);
        Assert.AreEqual(standing.BlueprintVersionRef, check.Check.BlueprintVersionRef);
        Assert.IsTrue(group.IsReached);
        Assert.IsTrue(group.HoldsInstance);
    }

    // Why: other work at the placement would wait for the state lock the check takes, and a person asking learns now
    // rather than from a check that stalls behind a release.
    [TestMethod]
    public async Task ADriftCheckWhileOtherWorkHoldsThePlacement_IsRefused()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        await RequestAsync(scenario);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RequestAsync(scenario));

        // Then
        Assert.Contains("Other work is already running", refused.Message);
    }

    // Why: a chart's release is checked as a module's resources are: its objects compared with the cluster, on Helm's
    // fleet. A check made with the wrong tool would be routed to a fleet that cannot run it.
    [TestMethod]
    public async Task ADriftCheckOfAChartsRelease_IsMade_WithHelm()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario, BlueprintToolType.Helm);

        // When
        var group = await GroupOfAsync(await RequestAsync(scenario));

        // Then
        await using var reading = _database.NewContext();
        var check = await reading.Set<DriftCheckStepGroup>().SingleAsync();
        Assert.AreEqual(BlueprintToolType.Helm, check.Tool);
        Assert.IsTrue(await reading.Workflows.OfType<DriftCheckWorkflow>().AnyAsync(workflow => workflow.Id == group.WorkflowId));
    }

    // Why: a chart's report names each object by what Kubernetes calls it, and an object marked as the release's that
    // it does not install is extra, not changed: lost on the way, the page could not say which namespace and kind to
    // look in, nor tell a stray object from one changed by hand.
    [TestMethod]
    public async Task WhatAChartsCheckFound_KeepsEachObjectsName_AndWhatIsExtra()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario, BlueprintToolType.Helm);
        var group = await GroupOfAsync(await RequestAsync(scenario));
        await PrepareAsync(group.Id);
        var deployment = new KubernetesObjectInput("apps/v1", "Deployment", "shop", "web");

        // When
        await RecordAsync(
            group.Id,
            [
                new DriftedResourceInput(
                    "shop/Deployment/web", "Changed", ["/spec/replicas"], """{"spec":{"replicas":2}}""", """{"spec":{"replicas":3}}""",
                    Kubernetes: deployment),
                new DriftedResourceInput(
                    "shop/ServiceAccount/stray", "Extra", After: """{"metadata":{"name":"stray"}}""",
                    Kubernetes: new KubernetesObjectInput("v1", "ServiceAccount", "shop", "stray"))
            ],
            [new UnchangedResourceInput("shop/Service/web", """{"spec":{}}""", Kubernetes: new KubernetesObjectInput("v1", "Service", "shop", "web"))]);

        // Then
        var read = (await DriftAsync(scenario)).LatestCheck!.Report!;
        Assert.AreEqual(DriftChange.Changed, read.Drifted[0].Change);
        Assert.AreEqual(new KubernetesObjectDto("apps/v1", "Deployment", "shop", "web"), read.Drifted[0].Kubernetes);
        Assert.AreEqual(DriftChange.Extra, read.Drifted[1].Change);
        Assert.IsNull(read.Drifted[1].Before);
        Assert.AreEqual("Service", read.Unchanged[0].Kubernetes!.Kind);
        Assert.AreEqual(2, (await DriftAsync(scenario)).LatestCheck!.Count);
    }

    // Why: a change a rule of the blueprint version leaves out is not drift, so the placement must not read drifted for
    // it and nobody is told of it. Dropped from the report instead, a reader would see a value move with no word of it.
    [TestMethod]
    public async Task AChangeOnlyARuleLeavesOut_IsKeptWithItsRule_AndIsNotDrift()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var group = await GroupOfAsync(await RequestAsync(scenario));
        await PrepareAsync(group.Id);
        var leftOut = new LeftOutChangeInput("desired_capacity", "every aws_autoscaling_group");

        // When
        await RecordAsync(
            group.Id,
            [],
            [
                new UnchangedResourceInput(
                    "aws_autoscaling_group.web", """{"desired_capacity":5}""", Before: """{"desired_capacity":2}""",
                    LeftOut: [leftOut, leftOut])
            ]);

        // Then
        var drift = await DriftAsync(scenario);
        var unchanged = drift.LatestCheck!.Report!.Unchanged.Single();
        Assert.IsFalse(drift.HasDrifted);
        Assert.AreEqual(0, drift.LatestCheck.Count);
        Assert.AreEqual("""{"desired_capacity":2}""", unchanged.Before);
        Assert.AreEqual(new LeftOutChangeDto("desired_capacity", "every aws_autoscaling_group", ReadOnly: false), unchanged.LeftOut.Single());
    }

    // Why: a check asks about what stands, so it reads the state and the module with what they were built with. Worked
    // out again, a moved target or a changed input would be read as drift the cloud never had.
    [TestMethod]
    public async Task ADriftChecksFirstStep_ResolvesWhatStands_WithTheValuesItWasAppliedWith()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var standing = await StandAsync(scenario);
        var group = await GroupOfAsync(await RequestAsync(scenario));

        // When
        await ResolveAsync(group.Id);

        // Then
        var resolved = (await GroupOfAsync(group.WorkflowId)).FindStep(InstanceWorkflow.Keys.Resolve)!;
        var report = (ResolveConfigurationReport)resolved.Report!;

        Assert.AreEqual(StepStatus.Succeeded, resolved.Status);
        Assert.AreEqual(standing.ExecutionTargetRef, report.ExecutionTargetRef);
        Assert.AreEqual(standing.ToolContext, report.ToolContext);
        Assert.AreEqual(Applied, report.Inputs!.ValuesJson);
    }

    // Why: what the tool found is the placement's to keep, so its page and its list read drifted while it stands; kept
    // only on the step, nobody would see it without opening the check.
    [TestMethod]
    public async Task WhatTheToolFound_IsRecordedOnTheStep_AndKeptOnThePlacement()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var group = await GroupOfAsync(await RequestAsync(scenario));
        await PrepareAsync(group.Id);

        // When
        await RecordAsync(
            group.Id,
            [
                new DriftedResourceInput(
                    "aws_s3_bucket.this", "Changed", ["tags", "acl", "password", "tags"],
                    Before: """{"acl":"private","tags":{"team":"a"}}""", After: """{"acl":"public-read","tags":{"team":"b"}}""",
                    Sensitive: ["password"]),
                new DriftedResourceInput("aws_iam_role.reader", "Gone", Before: """{"name":"reader"}""")
            ],
            [new UnchangedResourceInput("aws_kms_key.this", """{"enabled":true}"""), new UnchangedResourceInput("aws_db_instance.this")]);

        // Then
        var drift = (DriftReport)(await GroupOfAsync(group.WorkflowId)).FindStep(InstanceWorkflow.Keys.Drift)!.Report!;
        Assert.AreSequenceEqual(["aws_iam_role.reader", "aws_s3_bucket.this"], drift.Drifted.Select(each => each.Address).ToList());
        Assert.AreSequenceEqual(["acl", "password", "tags"], drift.Drifted[1].Attributes.ToList());
        Assert.AreEqual("""{"acl":"public-read","tags":{"team":"b"}}""", drift.Drifted[1].After);
        Assert.AreSequenceEqual(["password"], drift.Drifted[1].Sensitive!.ToList());

        var read = await DriftAsync(scenario);
        Assert.IsTrue(read.HasDrifted);
        Assert.IsFalse(read.VersionsDiffer);
        Assert.AreEqual(2, read.LatestCheck!.Count);
        Assert.AreEqual(group.WorkflowId, read.LatestCheck.WorkflowId);
        Assert.AreEqual(DriftChange.Gone, read.LatestCheck.Report!.Drifted[0].Change);
        Assert.AreEqual("""{"name":"reader"}""", read.LatestCheck.Report.Drifted[0].Before);
        Assert.AreSequenceEqual(
            ["aws_db_instance.this", "aws_kms_key.this"], read.LatestCheck.Report.Unchanged.Select(each => each.Address).ToList());
        Assert.IsTrue(read.CanBeChecked);
    }

    // Why: drift is not failure. A check that found changes did its work; answered as failed, its row would send the
    // reader to look for a fault in the check rather than in what stands.
    [TestMethod]
    public async Task ACheckThatFoundDrift_IsAnsweredDrifted_NotFailed()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var group = await GroupOfAsync(await RequestAsync(scenario));
        await PrepareAsync(group.Id);

        // When
        await RecordAsync(group.Id, new DriftedResourceInput("aws_s3_bucket.this", "Changed", ["acl"]));

        await using (var ending = _database.NewContext())
        {
            // As the workflow's progress ends it once its one group has.
            var check = (await new WorkflowRepository(ending).GetAsync(group.WorkflowId))!;
            check.EndAttempt(1, AttemptStatus.Succeeded, null, null);
            await ending.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var principal = new TestPrincipal(scenario.ActorId) { Permissions = [Permission.AutomationWorkflowsRead, Permission.CatalogComponentsRead] };
        var read = (await new GetWorkflowQueryHandler(
                new WorkflowRepository(reading), DeliveryScenario.Details(reading, principal), DeliveryScenario.ActivitySubjects(reading, principal))
            .Handle(new GetWorkflowQuery(group.WorkflowId), CancellationToken.None))!;

        Assert.AreEqual(AttemptStatus.Succeeded, read.Status);
        Assert.AreEqual(new WorkflowCheckReportDto(false, "Drifted (1)", Drifted: true), read.Answer);
        Assert.StartsWith("Check ", read.Title);
        Assert.EndsWith(" for drift", read.Title);
    }

    // Why: the worker records a finding at least once (ADR007). Sent again, the same report must not seal the step's
    // transcript twice or touch the placement again.
    [TestMethod]
    public async Task TheSameFindingSentAgain_ChangesNothing()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var group = await GroupOfAsync(await RequestAsync(scenario));
        await PrepareAsync(group.Id);
        await RecordAsync(group.Id, new DriftedResourceInput("aws_s3_bucket.this", "Changed", ["tags"]));

        await using var before = _database.NewContext();
        var token = (await before.WorkloadInstances.SingleAsync(instance => instance.Id == scenario.Placement.Id)).ConcurrencyToken;

        // When
        await RecordAsync(group.Id, new DriftedResourceInput("aws_s3_bucket.this", "Changed", ["tags"]));

        // Then
        await using var after = _database.NewContext();
        Assert.AreEqual(token, (await after.WorkloadInstances.SingleAsync(instance => instance.Id == scenario.Placement.Id)).ConcurrencyToken);
    }

    // Why: the page offers Check for drift from what the server says; a chart's placement is checked as a module's is,
    // so it must be offered there too.
    [TestMethod]
    public async Task AChartsPlacement_CanBeChecked()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario, BlueprintToolType.Helm);

        // When
        var read = await DriftAsync(scenario);

        // Then
        Assert.IsTrue(read.CanBeChecked);
        Assert.IsNull(read.CannotBeCheckedBecause);
        Assert.IsNull(read.LatestCheck);
    }

    // ── A group that stopped though nobody cancelled it ──

    // Why: on the lab a drift check's heartbeat lapsed, and its worker ended the group as cancelled though nobody had
    // asked. The check then read Succeeded with no finding, and offered no retry.
    [TestMethod]
    public async Task ACheckWhoseGroupStopped_ThoughNobodyCancelledIt_Fails()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await StandAsync(scenario);
        var group = await GroupOfAsync(await RequestAsync(scenario));
        await PrepareAsync(group.Id);

        // When
        await using (var writing = _database.NewContext())
        {
            await new MarkGroupCancelledCommandHandler(
                    new GroupExecutionRepository(writing), new StepTranscriptRecorder(_store), new TestPrincipal(null))
                .Handle(new MarkGroupCancelledCommand(group.Id, InstanceWorkflow.Keys.Drift), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        await VersionProvisions.AdvanceAsync(_database, group.WorkflowId);

        // Then
        await using var reading = _database.NewContext();
        var attempt = (await new WorkflowRepository(reading).GetAsync(group.WorkflowId))!.LatestAttempt!;

        Assert.AreEqual(StepStatus.Cancelled, (await GroupOfAsync(group.WorkflowId)).Status);
        Assert.AreEqual(AttemptStatus.Failed, attempt.Status);
        StringAssert.Contains(attempt.Reason, "nobody cancelled it");
    }
}
