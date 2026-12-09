using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// A check and a reading are work a subject's Activity lists and opens: a target's checks, a credential's, and a
/// blueprint's version checks with the readings of its versions' sources — each only to a reader who may read that
/// subject. Each is titled by what it checked, and says what it found once it ended.
/// </summary>
[TestClass]
public class CheckActivityTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>Reads work, and every subject a check or a reading is about.</summary>
    private static readonly Permission[] ReadsEverything =
    [
        Permission.AutomationWorkflowsRead,
        Permission.InfrastructureExecutionTargetsRead,
        Permission.InfrastructureCredentialsRead,
        Permission.InfrastructureBlueprintsRead
    ];

    private static TestPrincipal Reader(params Permission[] held) => new(null) { Permissions = held };

    private static BlueprintArtifactSource GitSource(string path) =>
        new GitSource("https://github.com/acme/zones", "v2.0.0", path);

    /// <summary>
    /// What these tests check and read: the scenario's target, a credential that opens Git sources, and a landing zone
    /// whose draft 2.0.0 has a foundation and a slot level.
    /// </summary>
    private sealed record Subjects(
        DeliveryScenario Scenario,
        Credential Credential,
        EnvironmentBlueprint Zone,
        EnvironmentBlueprintVersion Version);

    private async Task<Subjects> SeedAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var context = _database.Context;

        var credential = Credential.Register(
            QualifiedName.In("platform", "github-ci"),
            new HttpsTokenIdentity("x-access-token", "https://github.com"),
            new ProtectedSecret("ciphertext", "test", DateTimeOffset.UtcNow),
            scenario.OwnerId,
            null,
            scenario.ActorId);
        credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, ["https://github.com/acme"], scenario.ActorId);
        context.Credentials.Add(credential);

        var zone = TestData.EnvironmentBlueprint(scenario.OwnerId, scenario.ActorId);
        var version = zone.DraftNewVersion(
            "2.0.0", GitSource("modules/zone"), null, null, scenario.ActorId,
            composition: new BlueprintComposition(new TerraformTool(GitSource("modules/slot")), []));
        context.Blueprints.Add(zone);

        await context.SaveChangesAsync();
        return new Subjects(scenario, credential, zone, version);
    }

    /// <summary>
    /// Saves <paramref name="work"/> with a group execution per group, completes each step in <paramref name="found"/>
    /// with its report, and ends its first attempt where it <paramref name="ended"/>.
    /// </summary>
    private async Task<Guid> SaveAsync(Workflow work, bool ended, params (string Group, string Step, StepReport Report)[] found)
    {
        var context = _database.Context;
        context.Workflows.Add(work);

        List<GroupExecution> executions =
            [.. work.Groups.Select(group => new GroupExecution(work, work.LatestAttempt!, group, createdById: null))];
        context.GroupExecutions.AddRange(executions);

        foreach (var (group, step, report) in found)
            executions.Single(execution => execution.GroupKey == group).CompleteStep(step, report, null);

        if (ended)
            work.EndAttempt(1, AttemptStatus.Succeeded, null, null);

        await context.SaveChangesAsync();
        return work.Id;
    }

    private Task<Guid> TargetCheckAsync(Subjects subjects, VerificationStatus status, bool ended = true) =>
        SaveAsync(
            CheckConnectionWorkflow.For(subjects.Scenario.ExecutionTarget, createdById: null),
            ended,
            (CheckConnectionWorkflow.GroupKeys.Target, CheckConnectionWorkflow.StepKeys.Probe, new ProbeTargetReport(status, null)));

    private Task<Guid> CredentialCheckAsync(Subjects subjects, VerifyIdentityReport identity, VerificationStatus git) =>
        SaveAsync(
            CheckConnectionWorkflow.For(subjects.Credential, createdById: null),
            ended: true,
            (CheckConnectionWorkflow.GroupKeys.Identity, CheckConnectionWorkflow.StepKeys.Probe, identity),
            (CheckConnectionWorkflow.GroupKeys.SourceAccess(BlueprintArtifactSourceType.Git), CheckConnectionWorkflow.StepKeys.Probe,
                new ProbeSourceAccessReport(git, null)));

    private Task<Guid> VersionCheckAsync(Subjects subjects) =>
        SaveAsync(
            CheckConnectionWorkflow.For(subjects.Version, createdById: null)!,
            ended: true,
            (CheckConnectionWorkflow.GroupKeys.Version, CheckConnectionWorkflow.StepKeys.Fetch,
                new FetchArtifactReport(BlueprintVersionAvailability.Available, null, "sha256:own")),
            (CheckConnectionWorkflow.GroupKeys.Version, CheckConnectionWorkflow.StepKeys.FetchSlot,
                new FetchArtifactReport(BlueprintVersionAvailability.Available, null, "sha256:slot")));

    /// <summary>
    /// A reading of the zone's version at <paramref name="level"/> that found <paramref name="inputs"/> and
    /// <paramref name="outputs"/>, imported into the draft where an import was asked.
    /// </summary>
    private async Task<Guid> ReadingAsync(Subjects subjects, EnvironmentLevel level, int inputs, int outputs, bool imported = false)
    {
        var tool = subjects.Version.ToolAt(level)!;
        var observation = SourceInterface.Observe(subjects.Zone.Id, subjects.Version.Id, level, subjects.Scenario.ActorId);

        if (imported)
            observation.RequestImport(tool.Source!, inputs: true, outputs: false, subjects.Scenario.ActorId);
        else
            observation.RequestReading(subjects.Scenario.ActorId);

        _database.Context.SourceInterfaces.Add(observation);
        await _database.Context.SaveChangesAsync();

        List<(string, string, StepReport)> found =
        [
            (InspectWorkflow.GroupKeys.Read, InspectWorkflow.StepKeys.Fetch,
                new FetchArtifactReport(BlueprintVersionAvailability.Available, null, "sha256:read")),
            (InspectWorkflow.GroupKeys.Read, InspectWorkflow.StepKeys.Read,
                new ReadInterfaceReport(SourceInterfaceState.Read, null, inputs, outputs)),
            (InspectWorkflow.GroupKeys.Read, InspectWorkflow.StepKeys.Record, new RecordInterfaceReport(1, 1))
        ];

        if (imported)
            found.Add((InspectWorkflow.GroupKeys.Read, InspectWorkflow.StepKeys.Import, new ImportInterfaceReport(true, "Inputs: added region.")));

        return await SaveAsync(InspectWorkflow.For(observation, tool, createdById: null), ended: true, [.. found]);
    }

    private async Task<Page<WorkflowSummaryDto>> ActivityAsync(Guid subjectId, ICurrentPrincipal reader, params string[] types)
    {
        await using var reading = _database.NewContext();

        return await new ListActivityQueryHandler(
                new WorkflowReadStore(reading), new WorkflowRepository(reading), DeliveryScenario.Details(reading, reader), DeliveryScenario.ActivitySubjects(reading, reader))
            .Handle(new ListActivityQuery(new ListActivityFilter(subjectId, types), Everything), CancellationToken.None);
    }

    private async Task<Page<WorkflowSummaryDto>> ActivityPageAsync(
        Guid subjectId, ICurrentPrincipal reader, PagingArguments paging, string? search = null)
    {
        await using var reading = _database.NewContext();

        return await new ListActivityQueryHandler(
                new WorkflowReadStore(reading),
                new WorkflowRepository(reading),
                DeliveryScenario.Details(reading, reader),
                DeliveryScenario.ActivitySubjects(reading, reader))
            .Handle(new ListActivityQuery(new ListActivityFilter(subjectId, Search: search), paging), CancellationToken.None);
    }

    private async Task<ActivityCountsDto> CountsAsync(Guid subjectId, ICurrentPrincipal reader)
    {
        await using var reading = _database.NewContext();

        return await new CountActivityQueryHandler(new WorkflowRepository(reading), DeliveryScenario.ActivitySubjects(reading, reader))
            .Handle(new CountActivityQuery(subjectId), CancellationToken.None);
    }

    private async Task<WorkflowDto?> ReadAsync(Guid id, ICurrentPrincipal? reader = null)
    {
        reader ??= Reader(ReadsEverything);
        await using var reading = _database.NewContext();

        return await new GetWorkflowQueryHandler(
                new WorkflowRepository(reading), DeliveryScenario.Details(reading, reader), DeliveryScenario.ActivitySubjects(reading, reader))
            .Handle(new GetWorkflowQuery(id), CancellationToken.None);
    }

    private static int CountOf(ActivityCountsDto counts, WorkflowType type) => counts.ByType.Single(count => count.Type == type).Count;

    // ── Listed in a subject's Activity ──

    // Why: an Activity tab reads its rows a cursor page at a time (ADR009). Work started while a reader pages is newest,
    // so it lands before the cursor, and the next page must neither repeat a row nor skip one. A search pages the rows
    // it matched in memory, and holds in the same way.
    [TestMethod]
    [DataRow(null)]
    [DataRow("Check")]
    public async Task ATargetsActivity_PagedByCursor_SkipsNothingAndRepeatsNothing_WhenWorkStarts(string? search)
    {
        // Given
        var subjects = await SeedAsync();
        for (var count = 0; count < 4; count++)
            await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var target = subjects.Scenario.ExecutionTarget.Id;
        var reader = Reader(ReadsEverything);
        var before = await ActivityPageAsync(target, reader, new PagingArguments(50), search);

        // When
        var first = await ActivityPageAsync(target, reader, new PagingArguments(2), search);
        await Task.Delay(20);
        var started = await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var second = await ActivityPageAsync(
            target, reader, new PagingArguments(2, after: first.CreateCursor(first.Entries[^1])), search);
        var after = await ActivityPageAsync(target, reader, new PagingArguments(50), search);

        // Then
        Assert.AreEqual(started, after[0].Id);
        Assert.AreSequenceEqual([.. before.Take(2).Select(row => row.Id)], [.. first.Select(row => row.Id)]);
        Assert.AreSequenceEqual([.. before.Skip(2).Take(2).Select(row => row.Id)], [.. second.Select(row => row.Id)]);
    }

    // Why: a target's page shows its checks in its Activity tab. Listed only as work at instances, a target's tab would
    // be empty however often it was checked.
    [TestMethod]
    public async Task ATargetsActivity_ListsItsChecks_WithWhatEachFound()
    {
        // Given
        var subjects = await SeedAsync();
        var check = await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var reader = Reader(ReadsEverything);

        // When
        var listed = await ActivityAsync(subjects.Scenario.ExecutionTarget.Id, reader);
        var counts = await CountsAsync(subjects.Scenario.ExecutionTarget.Id, reader);

        // Then
        var row = listed.Items.Single();
        Assert.AreEqual(check, row.Id);
        Assert.AreEqual(WorkflowType.CheckConnection, row.Type);
        Assert.AreEqual($"Check {subjects.Scenario.ExecutionTarget.Name}", row.Title);
        Assert.AreEqual(new WorkflowCheckReportDto(true, "Reachable"), row.Answer);
        Assert.AreEqual(1, counts.Total);
        Assert.AreEqual(1, CountOf(counts, WorkflowType.CheckConnection));
    }

    [TestMethod]
    public async Task ACredentialsActivity_ListsItsChecks()
    {
        // Given
        var subjects = await SeedAsync();
        var check = await CredentialCheckAsync(
            subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, null), VerificationStatus.Reachable);
        await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var reader = Reader(ReadsEverything);

        // When
        var listed = await ActivityAsync(subjects.Credential.Id, reader);
        var counts = await CountsAsync(subjects.Credential.Id, reader);

        // Then
        Assert.AreEqual(check, listed.Items.Single().Id);
        Assert.AreEqual("Check platform/github-ci", listed.Items.Single().Title);
        Assert.AreEqual(1, counts.Total);
        Assert.AreEqual(1, CountOf(counts, WorkflowType.CheckConnection));
    }

    // Why: a blueprint's checks are of its versions and its readings of their sources, never of the blueprint itself.
    // Looked up by the blueprint's id alone, its Activity would list none of them.
    [TestMethod]
    public async Task ABlueprintsActivity_ListsItsVersionsChecks_AndTheReadingsOfTheirSources()
    {
        // Given
        var subjects = await SeedAsync();
        var check = await VersionCheckAsync(subjects);
        var foundation = await ReadingAsync(subjects, EnvironmentLevel.Foundation, inputs: 4, outputs: 2);
        var slot = await ReadingAsync(subjects, EnvironmentLevel.Slot, inputs: 1, outputs: 1);
        await SaveAsync(CheckConnectionWorkflow.For(subjects.Scenario.BlueprintVersion, createdById: null)!, ended: false);
        var reader = Reader(ReadsEverything);

        // When
        var listed = await ActivityAsync(subjects.Zone.Id, reader);
        var readings = await ActivityAsync(subjects.Zone.Id, reader, nameof(WorkflowType.InspectModule));
        var counts = await CountsAsync(subjects.Zone.Id, reader);

        // Then
        Assert.AreSequenceEqual([check, foundation, slot], listed.Items.Select(row => row.Id).ToList(), SequenceOrder.InAnyOrder);
        Assert.AreSequenceEqual([foundation, slot], readings.Items.Select(row => row.Id).ToList(), SequenceOrder.InAnyOrder);
        Assert.AreEqual(3, counts.Total);
        Assert.AreEqual(1, CountOf(counts, WorkflowType.CheckConnection));
        Assert.AreEqual(2, CountOf(counts, WorkflowType.InspectModule));
        Assert.AreEqual(0, CountOf(counts, WorkflowType.InspectChart));
    }

    // Why: a discarded draft leaves its blueprint, and its checks with it. Its readings, asked by blueprint, would stay
    // and read as "Read the module of a version", a version nobody can open.
    [TestMethod]
    public async Task ADiscardedDraft_TakesItsReadingsOutOfTheActivity_WithItsChecks()
    {
        // Given
        var subjects = await SeedAsync();
        await VersionCheckAsync(subjects);
        await ReadingAsync(subjects, EnvironmentLevel.Foundation, inputs: 4, outputs: 2);
        subjects.Zone.DiscardDraftVersion(subjects.Version.Id, subjects.Scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        var listed = await ActivityAsync(subjects.Zone.Id, Reader(ReadsEverything));
        var counts = await CountsAsync(subjects.Zone.Id, Reader(ReadsEverything));

        // Then
        Assert.IsEmpty(listed.Items);
        Assert.AreEqual(0, counts.Total);
    }

    // Why: what a check found — who a credential signs in as, which hosts answered — is its subject's to show. Listed to
    // anybody who reads work, it would show what the subject's own page refuses them.
    [TestMethod]
    public async Task AReaderWithoutTheSubjectsReadPermission_IsListedNoneOfItsChecksOrReadings()
    {
        // Given
        var subjects = await SeedAsync();
        await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        await CredentialCheckAsync(subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, null), VerificationStatus.Reachable);
        await VersionCheckAsync(subjects);
        await ReadingAsync(subjects, EnvironmentLevel.Foundation, inputs: 4, outputs: 2);
        var reader = Reader(Permission.AutomationWorkflowsRead);

        // When
        Guid[] subjectIds = [subjects.Scenario.ExecutionTarget.Id, subjects.Credential.Id, subjects.Zone.Id];
        List<Page<WorkflowSummaryDto>> listed = [];
        List<ActivityCountsDto> counted = [];

        foreach (var subjectId in subjectIds)
        {
            listed.Add(await ActivityAsync(subjectId, reader));
            counted.Add(await CountsAsync(subjectId, reader));
        }

        // Then
        Assert.IsTrue(listed.All(page => page.Items.Length == 0 && page.TotalCount is null or 0));
        Assert.IsTrue(counted.All(counts => counts.Total == 0));
    }

    // Why: the permission is the subject's own. A reader of targets is shown a target's checks, and not a credential's
    // because they read targets.
    [TestMethod]
    public async Task AReaderOfOneKindOfSubject_IsListedItsChecks_AndNoOtherKinds()
    {
        // Given
        var subjects = await SeedAsync();
        await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        await CredentialCheckAsync(subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, null), VerificationStatus.Reachable);
        var reader = Reader(Permission.AutomationWorkflowsRead, Permission.InfrastructureExecutionTargetsRead);

        // When
        var ofTheTarget = await ActivityAsync(subjects.Scenario.ExecutionTarget.Id, reader);
        var ofTheCredential = await ActivityAsync(subjects.Credential.Id, reader);

        // Then
        Assert.HasCount(1, ofTheTarget.Items);
        Assert.IsEmpty(ofTheCredential.Items);
    }

    // Why: work at instances is read under the permission to read work alone. Asking for a subject's read permission
    // there too would empty an environment's Activity for its own team.
    [TestMethod]
    public async Task WorkAtInstances_IsListedAsBefore_AndNoCheckJoinsIt()
    {
        // Given
        var subjects = await SeedAsync();
        var (preview, execution) = subjects.Scenario.NewSlotPreview();
        _database.Context.Workflows.Add(preview);
        _database.Context.GroupExecutions.Add(execution);
        await _database.Context.SaveChangesAsync();
        await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var reader = Reader(Permission.AutomationWorkflowsRead);

        // When
        var listed = await ActivityAsync(subjects.Scenario.Environment.Id, reader);
        var counts = await CountsAsync(subjects.Scenario.Environment.Id, reader);
        var opened = await ReadAsync(preview.Id, reader);

        // Then
        var row = listed.Items.Single();
        Assert.AreEqual(preview.Id, row.Id);
        Assert.AreEqual(WorkflowType.DraftVersionPreview, row.Type);
        Assert.IsNull(row.Answer);
        Assert.AreEqual(1, counts.Total);
        Assert.AreEqual(0, CountOf(counts, WorkflowType.CheckConnection));
        Assert.IsNotNull(opened);
        Assert.IsNull(opened.Answer);
    }

    // ── Opened as work ──

    [TestMethod]
    public async Task ACheckAndAReading_AreOpened_ByAReaderOfTheirSubject()
    {
        // Given
        var subjects = await SeedAsync();
        var target = await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var credential = await CredentialCheckAsync(
            subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, null), VerificationStatus.Reachable);
        var version = await VersionCheckAsync(subjects);
        var reading = await ReadingAsync(subjects, EnvironmentLevel.Foundation, inputs: 4, outputs: 2);

        // When
        var openedTarget = await ReadAsync(target, Reader(Permission.AutomationWorkflowsRead, Permission.InfrastructureExecutionTargetsRead));
        var openedCredential = await ReadAsync(credential, Reader(Permission.AutomationWorkflowsRead, Permission.InfrastructureCredentialsRead));
        var openedVersion = await ReadAsync(version, Reader(Permission.AutomationWorkflowsRead, Permission.InfrastructureBlueprintsRead));
        var openedReading = await ReadAsync(reading, Reader(Permission.AutomationWorkflowsRead, Permission.InfrastructureBlueprintsRead));

        // Then
        Assert.IsInstanceOfType<CheckConnectionWorkflowDto>(openedTarget);
        Assert.IsInstanceOfType<CheckConnectionWorkflowDto>(openedCredential);
        Assert.IsInstanceOfType<CheckConnectionWorkflowDto>(openedVersion);
        var read = Assert.IsInstanceOfType<InspectModuleWorkflowDto>(openedReading);
        Assert.AreEqual(subjects.Version.Id, read.BlueprintVersionId);
    }

    // Why: a check's details show what its subject's page would. Opened by id, a check would otherwise reach a reader
    // the subject's page turns away.
    [TestMethod]
    public async Task ACheckOrAReading_IsNull_ToAReaderWithoutItsSubjectsReadPermission()
    {
        // Given
        var subjects = await SeedAsync();
        var target = await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var credential = await CredentialCheckAsync(
            subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, null), VerificationStatus.Reachable);
        var version = await VersionCheckAsync(subjects);
        var reading = await ReadingAsync(subjects, EnvironmentLevel.Foundation, inputs: 4, outputs: 2);
        var readsWorkAndTargets = Reader(Permission.AutomationWorkflowsRead, Permission.InfrastructureExecutionTargetsRead);

        // When
        var openedTarget = await ReadAsync(target, readsWorkAndTargets);
        var openedCredential = await ReadAsync(credential, readsWorkAndTargets);
        var openedVersion = await ReadAsync(version, readsWorkAndTargets);
        var openedReading = await ReadAsync(reading, readsWorkAndTargets);

        // Then
        Assert.IsNotNull(openedTarget);
        Assert.IsNull(openedCredential);
        Assert.IsNull(openedVersion);
        Assert.IsNull(openedReading);
    }

    // ── What each is called ──

    // Why: every row of a blueprint's Activity is about one of its versions. Titled only "Connection check" or "Read the
    // module", a reader could not tell which version each was about, nor which level.
    [TestMethod]
    public async Task ChecksAndReadings_AreTitledByWhatTheyChecked_AndThoseOfAVersionCarryItsTag()
    {
        // Given
        var subjects = await SeedAsync();
        var target = await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var credential = await CredentialCheckAsync(
            subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, null), VerificationStatus.Reachable);
        var version = await VersionCheckAsync(subjects);
        var foundation = await ReadingAsync(subjects, EnvironmentLevel.Foundation, inputs: 4, outputs: 2);
        var slot = await ReadingAsync(subjects, EnvironmentLevel.Slot, inputs: 1, outputs: 1);

        var chart = TestData.WorkloadBlueprint(subjects.Scenario.OwnerId, subjects.Scenario.ActorId);
        var chartDraft = chart.DraftNewVersion("1.0.0", TestData.Source(), null, null, subjects.Scenario.ActorId);
        _database.Context.Blueprints.Add(chart);
        var chartObservation = SourceInterface.Observe(chart.Id, chartDraft.Id, level: null, subjects.Scenario.ActorId);
        _database.Context.SourceInterfaces.Add(chartObservation);
        await _database.Context.SaveChangesAsync();
        var chartReading = await SaveAsync(InspectWorkflow.For(chartObservation, chartDraft.Tool, createdById: null), ended: false);

        // When
        var read = new Dictionary<Guid, WorkflowDto>();
        foreach (var id in new[] { target, credential, version, foundation, slot, chartReading })
            read[id] = (await ReadAsync(id))!;

        // Then
        Assert.AreEqual($"Check {subjects.Scenario.ExecutionTarget.Name}", read[target].Title);
        Assert.IsNull(read[target].VersionTag);
        Assert.AreEqual("Check platform/github-ci", read[credential].Title);
        Assert.IsNull(read[credential].VersionTag);
        Assert.AreEqual("Check 2.0.0", read[version].Title);
        Assert.AreEqual("2.0.0", read[version].VersionTag);
        Assert.AreEqual("Read the module of 2.0.0", read[foundation].Title);
        Assert.AreEqual("2.0.0", read[foundation].VersionTag);
        Assert.AreEqual("Read the module of 2.0.0 at the slot level", read[slot].Title);
        Assert.AreEqual("2.0.0", read[slot].VersionTag);
        Assert.AreEqual("Read the chart of 1.0.0", read[chartReading].Title);
        Assert.AreEqual("1.0.0", read[chartReading].VersionTag);
    }

    // ── What each found ──

    // Why: a check that heard "unreachable" has still succeeded as work. Said as "Succeeded", its row would read as good
    // news about a target nobody can reach.
    [TestMethod]
    public async Task ATargetsCheck_IsAnsweredWithWhatTheTargetSaid()
    {
        // Given
        var subjects = await SeedAsync();
        var reachable = await TargetCheckAsync(subjects, VerificationStatus.Reachable);
        var unreachable = await TargetCheckAsync(subjects, VerificationStatus.Unreachable);

        // When
        var whenReached = await ReadAsync(reachable);
        var whenNot = await ReadAsync(unreachable);

        // Then
        Assert.AreEqual(new WorkflowCheckReportDto(true, "Reachable"), whenReached!.Answer);
        Assert.AreEqual(new WorkflowCheckReportDto(false, "Unreachable"), whenNot!.Answer);
        Assert.AreEqual(AttemptStatus.Succeeded, whenNot.Status);
    }

    // Why: a credential is checked in parts. Where one part fails, the answer has to say which, or its owner would look
    // for the fault in the wrong place.
    [TestMethod]
    public async Task ACredentialsCheck_SaysTheWordItsPartsShare_OrPassed_AndNamesThePartThatFailed()
    {
        // Given
        var subjects = await SeedAsync();
        var shared = await CredentialCheckAsync(
            subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, null), VerificationStatus.Reachable);
        var agreed = await CredentialCheckAsync(
            subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, "octocat"), VerificationStatus.Reachable);
        var failed = await CredentialCheckAsync(
            subjects, new VerifyIdentityReport(VerificationStatus.Reachable, null, "octocat"), VerificationStatus.Unauthorized);

        // When
        var whenShared = await ReadAsync(shared);
        var whenAgreed = await ReadAsync(agreed);
        var whenFailed = await ReadAsync(failed);

        // Then
        Assert.AreEqual(new WorkflowCheckReportDto(true, "Reachable"), whenShared!.Answer);
        Assert.AreEqual(new WorkflowCheckReportDto(true, "Passed"), whenAgreed!.Answer);
        Assert.AreEqual(new WorkflowCheckReportDto(false, "Unauthorized: Git sources"), whenFailed!.Answer);
    }

    [TestMethod]
    public async Task AVersionCheckThatFoundEveryLevel_IsAnsweredAvailable()
    {
        // Given
        var subjects = await SeedAsync();
        var check = await VersionCheckAsync(subjects);

        // When
        var read = await ReadAsync(check);
        var row = (await ActivityAsync(subjects.Zone.Id, Reader(ReadsEverything))).Items.Single();

        // Then
        Assert.AreEqual(new WorkflowCheckReportDto(true, "Available"), read!.Answer);
        Assert.AreEqual(read.Answer, row.Answer);
    }

    // Why: a reading's author waits to see what was read and whether it reached the draft. "Available" — what its fetch
    // found — would tell them neither.
    [TestMethod]
    public async Task AReading_SaysWhatItRead_AndThatItWasImported()
    {
        // Given
        var subjects = await SeedAsync();
        var read = await ReadingAsync(subjects, EnvironmentLevel.Foundation, inputs: 4, outputs: 2);
        var imported = await ReadingAsync(subjects, EnvironmentLevel.Slot, inputs: 1, outputs: 1, imported: true);

        // When
        var whenRead = await ReadAsync(read);
        var whenImported = await ReadAsync(imported);

        // Then
        Assert.AreEqual(new WorkflowCheckReportDto(true, "Read: 4 inputs, 2 outputs"), whenRead!.Answer);
        Assert.AreEqual(new WorkflowCheckReportDto(true, "Read: 1 input, 1 output, imported"), whenImported!.Answer);
    }

    // Why: a step's report is what one part found so far. Said while the check runs, it would read as the answer of a
    // check whose other parts have not been asked yet.
    [TestMethod]
    public async Task ACheck_HasNoAnswer_WhileItRuns()
    {
        // Given
        var subjects = await SeedAsync();
        var running = await TargetCheckAsync(subjects, VerificationStatus.Reachable, ended: false);

        // When
        var read = await ReadAsync(running);
        var row = (await ActivityAsync(subjects.Scenario.ExecutionTarget.Id, Reader(ReadsEverything))).Items.Single();

        // Then
        Assert.AreEqual(AttemptStatus.Running, read!.Status);
        Assert.IsNull(read.Answer);
        Assert.IsNull(row.Answer);
    }
}
