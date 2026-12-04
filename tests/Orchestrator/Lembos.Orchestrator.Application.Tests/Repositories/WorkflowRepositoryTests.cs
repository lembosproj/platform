using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Microsoft.EntityFrameworkCore;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.CheckConnectionWorkflow;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

[TestClass]
public class WorkflowRepositoryTests
{
    private OrchestratorDatabase _database = null!;
    private Guid _actorId;
    private Guid _ownerId;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _actorId = actor.Id;
        _ownerId = owner.Id;
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // ── Workflows ──

    // Why: the first step works out the configuration from what the group works on, and a page lists the workflow by
    // it. The step's seal says where its transcript is. If either were read back wrongly, a plan would run for another
    // instance, or lose what it printed.
    [TestMethod]
    public async Task AProvisionWorkflow_IsReadBackWithItsGroupsKinds_WhatTheyWorkOn_AndItsStepSeals()
    {
        // Given
        var environment = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var group = new ProvisionStepGroup(
            InstanceType.Foundation,
            EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()),
            environment, "eu", BlueprintToolType.Terraform,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
            specVersionRef: null);
        var written = ProvisionWorkflow.For(environment, [group], _actorId);
        var execution = new GroupExecution(written, written.LatestAttempt!, written.InstanceStepGroups.Single(), _actorId);
        var seal = new TranscriptSeal("transcripts/plan", 2048, 40, "sha256:abc");
        execution.SealStepTranscript(InstanceWorkflow.Keys.Init, seal, _actorId);

        new WorkflowRepository(_database.Context).Add(written);
        new GroupExecutionRepository(_database.Context).Add(execution);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var read = Assert.IsInstanceOfType<ProvisionWorkflow>(await new WorkflowRepository(reading).GetAsync(written.Id));
        var executed = (await new GroupExecutionRepository(reading).FindByStepAsync(
            execution.FindStep(InstanceWorkflow.Keys.Init)!.Id))!;

        // Then
        var readGroup = Assert.IsInstanceOfType<ProvisionStepGroup>(read.InstanceStepGroups.Single());
        Assert.AreEqual(group.InstanceRef, readGroup.InstanceRef);
        Assert.AreEqual(group.EnvironmentVersionRef, readGroup.EnvironmentVersionRef);
        Assert.AreEqual(InstanceType.Foundation, readGroup.Level);
        Assert.AreEqual("eu", readGroup.SlotName);
        Assert.AreSequenceEqual(group.Steps, readGroup.Steps);
        Assert.AreEqual(WorkflowType.Provision, executed.WorkflowType);
        Assert.AreEqual(seal, executed.FindStep(InstanceWorkflow.Keys.Init)!.Transcript);
        Assert.IsNull(executed.FindStep(InstanceWorkflow.Keys.Plan)!.Transcript);
    }

    // Why: the instance lease is a unique index over the group executions that hold an instance. Two groups reaching
    // one instance at the same moment both pass the request's check; only the index stops the second from being saved.
    [TestMethod]
    public async Task ASecondGroupReachingAnInstanceAnotherHolds_IsRefusedWhenSaved()
    {
        // Given: two plans of one instance, made apart so the request's check could not see the other
        var instance = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7());
        var subject = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var first = DraftVersionPreviewWorkflow.For(subject, [APreview(subject, instance: instance)], "sha256:draft", _actorId);
        new WorkflowRepository(_database.Context).Add(first);
        new GroupExecutionRepository(_database.Context).Add(
            new GroupExecution(first, first.LatestAttempt!, first.InstanceStepGroups.Single(), _actorId));
        await _database.Context.SaveChangesAsync();

        await using var racing = _database.NewContext();
        var second = DraftVersionPreviewWorkflow.For(subject, [APreview(subject, instance: instance)], "sha256:draft", _actorId);
        new WorkflowRepository(racing).Add(second);
        new GroupExecutionRepository(racing).Add(
            new GroupExecution(second, second.LatestAttempt!, second.InstanceStepGroups.Single(), _actorId));

        // When / Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => racing.SaveChangesAsync());
        Assert.Contains("at the same moment", refused.Message);
    }

    [TestMethod]
    public async Task AnInstance_IsFreeAgain_OnceItsHolderEnded()
    {
        // Given
        var environment = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var group = APreview(environment);
        var plan = DraftVersionPreviewWorkflow.For(environment, [group], "sha256:draft", _actorId);
        var execution = new GroupExecution(plan, plan.LatestAttempt!, plan.InstanceStepGroups.Single(), _actorId);
        new WorkflowRepository(_database.Context).Add(plan);
        new GroupExecutionRepository(_database.Context).Add(execution);
        await _database.Context.SaveChangesAsync();

        await using (var reading = _database.NewContext())
            Assert.AreEqual(execution.Id, (await new GroupExecutionRepository(reading).FindHolderAsync(group.RequireInstance().Id))?.Id);

        // When
        execution.Cancel("Not needed.", _actorId);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var after = _database.NewContext();
        Assert.IsNull(await new GroupExecutionRepository(after).FindHolderAsync(group.RequireInstance().Id));
    }

    // Why: every type of workflow is one table, its steps a JSON column per group, and its attempts the base's numbered
    // versions under another name. Any one mapped wrongly reads back work laid out otherwise than it was asked for.
    [TestMethod]
    public async Task CheckConnection_ForATarget_IsReadBackAsItWasLaidOut()
    {
        var target = TestData.ExecutionTarget(_ownerId, _actorId);
        var written = CheckConnectionWorkflow.For(target, _actorId);
        new WorkflowRepository(_database.Context).Add(written);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var read = Assert.IsInstanceOfType<CheckConnectionWorkflow>(await new WorkflowRepository(reading).GetAsync(written.Id));

        Assert.AreEqual(WorkflowType.CheckConnection, read.Type);
        Assert.AreEqual(target.ToRef(), read.Subject);
        var group = read.Groups.Single();
        Assert.AreEqual(GroupKeys.Target, group.Key);
        Assert.AreEqual("The target", group.Label);
        Assert.AreSequenceEqual([new Step(StepKeys.Probe, WorkflowStepType.ProbeTarget, $"Reach {target.Name}")], group.Steps);
        Assert.IsEmpty(group.DependsOn);
        var attempt = read.Attempts.Single();
        Assert.AreEqual(1, attempt.Sequence);
        Assert.AreEqual(AttemptStatus.Running, attempt.Status);
        Assert.AreEqual(_actorId, attempt.CreatedById);
        Assert.IsTrue(read.IsRunning);
    }

    // Why: rows come back in no order of their own, so a group's place is a column. Lost, a credential's uses would be
    // drawn under each other's headings; lost dependencies would start a group before the one it waits on.
    [TestMethod]
    public async Task CheckConnection_ForACredential_KeepsItsGroupsInOrder_WithTheirStepsAndDependencies()
    {
        var credential = GitAndOciToken();
        var written = CheckConnectionWorkflow.For(credential, _actorId);
        var oci = written.FindGroup(GroupKeys.SourceAccess(BlueprintArtifactSourceType.Oci))!;
        new WorkflowRepository(_database.Context).Add(written);
        // No type lays a dependency out yet, so the column is given one as the tracker would write the field.
        _database.Context.Entry(oci).Property<List<string>>("_dependsOn").CurrentValue =
            [GroupKeys.Identity, GroupKeys.SourceAccess(BlueprintArtifactSourceType.Git)];
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var read = (await new WorkflowRepository(reading).GetAsync(written.Id))!;

        Assert.AreEqual(credential.ToRef(), read.Subject);
        Assert.AreSequenceEqual(
            [GroupKeys.Identity, GroupKeys.SourceAccess(BlueprintArtifactSourceType.Git), oci.Key],
            read.Groups.Select(group => group.Key));
        Assert.AreSequenceEqual(["Who it signs in as", "Git sources", "Oci sources"], read.Groups.Select(group => group.Label));
        Assert.AreSequenceEqual([0, 1, 2], read.Groups.Select(group => group.Order));

        foreach (var group in read.Groups)
            Assert.AreSequenceEqual(written.FindGroup(group.Key)!.Steps, group.Steps, group.Key);

        Assert.AreSequenceEqual(
            [GroupKeys.Identity, GroupKeys.SourceAccess(BlueprintArtifactSourceType.Git)],
            read.FindGroup(oci.Key)!.DependsOn);
        Assert.IsEmpty(read.FindGroup(GroupKeys.Identity)!.DependsOn);
    }

    // Why: a retry is a new attempt under a workflow already stored — the shape that, with a key the domain assigns, EF
    // takes for an existing row and updates nothing.
    [TestMethod]
    public async Task Retry_AddsTheSecondAttempt_BesideTheFirstsEnding()
    {
        var workflow = CheckConnectionWorkflow.For(TestData.ExecutionTarget(_ownerId, _actorId), _actorId);
        new WorkflowRepository(_database.Context).Add(workflow);
        await _database.Context.SaveChangesAsync();

        await using (var retrying = _database.NewContext())
        {
            var stored = (await new WorkflowRepository(retrying).GetAsync(workflow.Id))!;
            stored.EndAttempt(1, AttemptStatus.Failed, "No session could be opened.", _actorId);
            stored.Retry(_actorId);
            await retrying.SaveChangesAsync();
        }

        await using var reading = _database.NewContext();
        var read = (await new WorkflowRepository(reading).GetAsync(workflow.Id))!;

        Assert.AreSequenceEqual([1, 2], read.Attempts.Select(attempt => attempt.Sequence));
        var first = read.FindAttempt(1)!;
        Assert.AreEqual(AttemptStatus.Failed, first.Status);
        Assert.AreEqual("No session could be opened.", first.Reason);
        Assert.IsNotNull(first.EndedAt);
        Assert.AreEqual(2, read.LatestAttempt!.Sequence);
        Assert.IsTrue(read.IsRunning);
    }

    // Why: a second ask for the same check waits behind the one running, and is settled by the last once it ended. The
    // older workflow, or another subject's, would send it to work already done or not its own.
    [TestMethod]
    public async Task GetLatestAsync_FindsTheNewerOfASubjectsWorkflows_RunningOrEnded()
    {
        var target = TestData.ExecutionTarget(_ownerId, _actorId);
        var repository = new WorkflowRepository(_database.Context);
        var older = repository.Add(CheckConnectionWorkflow.For(target, _actorId));
        older.EndAttempt(1, AttemptStatus.Succeeded, null, _actorId);
        await _database.Context.SaveChangesAsync();
        var newer = repository.Add(CheckConnectionWorkflow.For(target, _actorId));
        repository.Add(CheckConnectionWorkflow.For(TestData.ExecutionTarget(_ownerId, _actorId, name: "aws-staging"), _actorId));
        await _database.Context.SaveChangesAsync();

        await using (var reading = _database.NewContext())
        {
            var running = await new WorkflowRepository(reading).GetLatestAsync(WorkflowType.CheckConnection, target.ToRef());

            Assert.AreEqual(newer.Id, running?.Id);
            Assert.IsTrue(running!.IsRunning);
        }

        await using (var ending = _database.NewContext())
        {
            var stored = (await new WorkflowRepository(ending).GetAsync(newer.Id))!;
            stored.EndAttempt(1, AttemptStatus.Succeeded, null, _actorId);
            await ending.SaveChangesAsync();
        }

        await using var afterwards = _database.NewContext();
        var ended = await new WorkflowRepository(afterwards).GetLatestAsync(WorkflowType.CheckConnection, target.ToRef());

        Assert.AreEqual(newer.Id, ended?.Id);
        Assert.IsFalse(ended!.IsRunning);
        Assert.IsNull(await new WorkflowRepository(afterwards).GetLatestAsync(
            WorkflowType.CheckConnection, EntityRef.To(InfrastructureEntityTypes.Credential, target.Id)));
    }

    // ── Group executions ──

    // Why: what a step found is one JSON column holding a record per step type. A type written and not read again
    // fails every page and every worker that loads its group.
    [TestMethod]
    public async Task GroupExecution_EveryStepTypesReport_IsReadBackAsItWasWritten()
    {
        Workflow[] workflows =
        [
            CheckConnectionWorkflow.For(TestData.ExecutionTarget(_ownerId, _actorId), _actorId),
            CheckConnectionWorkflow.For(DirectoryApp(), _actorId),
            CheckConnectionWorkflow.For(PublishedVersion(), _actorId)!,
            InspectWorkflow.For(
                SourceInterface.Observe(Guid.CreateVersion7(), Guid.CreateVersion7(), level: null, _actorId),
                BlueprintTool.For(new ToolChoice(BlueprintToolType.Terraform), TestData.Source()), _actorId),
            DraftVersionPreviewWorkflow.For(PreviewedEnvironment, [APreview(PreviewedEnvironment)], "sha256:draft", _actorId),
            ProvisionWorkflow.For(
                EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()),
                [AGroup(), AGroup(tool: BlueprintToolType.Helm, slot: "us")],
                _actorId),
            ReleaseWorkflow.For(
                EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()),
                [
                    new ReleaseStepGroup(
                        InstanceType.Component,
                        EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
                        EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7()), "eu",
                        BlueprintToolType.Helm, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                        null, null, artifactRef: EntityRef.To(InfrastructureEntityTypes.Artifact, Guid.CreateVersion7()))
                ],
                _actorId),
            DriftCheckWorkflow.For(
                EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()),
                new DriftCheckStepGroup(
                    InstanceType.Resource,
                    EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
                    EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7()), "eu",
                    BlueprintToolType.Terraform, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                    null, null),
                _actorId),
            TeardownWorkflow.For(
                EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()),
                [
                    new TeardownStepGroup(
                        InstanceType.Resource,
                        EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
                        EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7()), "eu",
                        BlueprintToolType.Terraform, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                        null, null, grace: TimeSpan.FromHours(1), snapshotBeforeDestroy: true),
                    new TeardownStepGroup(
                        InstanceType.Resource,
                        EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
                        EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7()), "us",
                        BlueprintToolType.Helm, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                        null, null)
                ],
                "Retired.",
                _actorId),
            ADrain(endsSlot: false, withLevel: true),
            ADrain(endsSlot: true, withLevel: false),
            AVersionsProvision(),
            APathRelease()
        ];
        var executions = workflows
            .SelectMany(workflow => workflow.Groups.Select(group =>
                Completed(new GroupExecution(workflow, workflow.LatestAttempt!, group, _actorId))))
            .ToList();
        var repository = new WorkflowRepository(_database.Context);
        var executionRepository = new GroupExecutionRepository(_database.Context);
        foreach (var workflow in workflows)
            repository.Add(workflow);
        foreach (var execution in executions)
            executionRepository.Add(execution);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var reader = new GroupExecutionRepository(reading);

        foreach (var written in executions)
        {
            var read = (await reader.GetAsync(written.Id))!;

            Assert.AreEqual(written.Subject, read.Subject);
            Assert.AreEqual(written.GroupKey, read.GroupKey);
            Assert.AreEqual(StepStatus.Succeeded, read.Status);
            Assert.IsNotNull(read.EndedAt);
            Assert.AreSequenceEqual(
                written.Steps.Select(step => step.StepKey).Order(StringComparer.Ordinal),
                read.Steps.Select(step => step.StepKey).Order(StringComparer.Ordinal));

            foreach (var step in read.Steps)
            {
                Assert.AreEqual(StepStatus.Succeeded, step.Status, step.StepKey);
                Assert.AreEqual(ReportFor(step.Type), step.Report, step.StepKey);
                Assert.IsNotNull(step.StartedAt);
                Assert.IsNotNull(step.CompletedAt);
            }
        }

        // The round trip is only as good as what it covered.
        Assert.AreSequenceEqual(
            Enum.GetValues<WorkflowStepType>(),
            executions.SelectMany(execution => execution.Steps).Select(step => step.Type).Distinct().Order());
    }

    /// <summary>A slot's drain: kept, followed by its slot level's teardown, or ending a slot with no level.</summary>
    private DrainWorkflow ADrain(bool endsSlot, bool withLevel)
    {
        var environment = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var slot = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7());
        var drain = new DrainStepGroup(slot, "eu", endsSlot);

        var level = withLevel
            ? new TeardownStepGroup(
                InstanceType.Slot, slot, environment, "eu", BlueprintToolType.Terraform,
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()), null,
                after: [drain.Key])
            : null;

        return DrainWorkflow.For(environment, drain, level, _actorId);
    }

    // Why: steps that ended are told apart by status, and only an error, a reason or the count of workers lost says why.
    // Any one dropped reads a failed check as one that never said what went wrong.
    [TestMethod]
    public async Task GroupExecution_KeepsAFailure_AnInactiveStepsReason_AndItsInterruptions()
    {
        var workflow = CheckConnectionWorkflow.For(GitAndOciToken(), _actorId);
        var attempt = workflow.LatestAttempt!;
        var identity = new GroupExecution(workflow, attempt, workflow.FindGroup(GroupKeys.Identity)!, _actorId);
        identity.StartStep(StepKeys.Probe, null);
        identity.InterruptStep(StepKeys.Probe, retryAt: null, byId: null);
        identity.StartStep(StepKeys.Probe, null);
        identity.FailStep(StepKeys.Probe, "The issuer answered 500.", null);
        var oci = new GroupExecution(
            workflow, attempt, workflow.FindGroup(GroupKeys.SourceAccess(BlueprintArtifactSourceType.Oci))!, _actorId);
        oci.MarkStepInactive(StepKeys.Probe, "The credential no longer opens OCI sources.", null);
        var git = new GroupExecution(
            workflow, attempt, workflow.FindGroup(GroupKeys.SourceAccess(BlueprintArtifactSourceType.Git))!, _actorId);
        new WorkflowRepository(_database.Context).Add(workflow);
        var executions = new GroupExecutionRepository(_database.Context);
        executions.Add(identity);
        executions.Add(oci);
        executions.Add(git);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var reader = new GroupExecutionRepository(reading);
        var read = (await reader.ListForAttemptAsync(workflow.Id, attempt.Sequence)).ToDictionary(execution => execution.GroupKey);

        Assert.HasCount(3, read);
        var failed = read[identity.GroupKey];
        Assert.AreEqual(StepStatus.Failed, failed.Status);
        Assert.AreEqual(1, failed.Interruptions);
        Assert.IsNotNull(failed.EndedAt);
        var failedStep = failed.Steps.Single();
        Assert.AreEqual(StepStatus.Failed, failedStep.Status);
        Assert.AreEqual("The issuer answered 500.", failedStep.Error);
        Assert.IsNull(failedStep.Report);
        Assert.IsNotNull(failedStep.StartedAt);

        var inactive = read[oci.GroupKey];
        Assert.AreEqual(StepStatus.Inactive, inactive.Status);
        Assert.AreEqual(StepStatus.Inactive, inactive.Steps.Single().Status);
        Assert.AreEqual("The credential no longer opens OCI sources.", inactive.Steps.Single().Reason);
        Assert.IsNull(inactive.Steps.Single().StartedAt);
        Assert.IsNotNull(inactive.EndedAt);

        var pending = read[git.GroupKey];
        Assert.AreEqual(StepStatus.Pending, pending.Status);
        Assert.AreEqual(WorkflowStepType.ProbeSourceAccess, pending.Steps.Single().Type);
        Assert.IsNull(pending.EndedAt);

        Assert.IsEmpty(await reader.ListForAttemptAsync(workflow.Id, attempt.Sequence + 1));
    }

    // Why: workers report on a workflow's groups at once. Were saving one execution to write another's row or the
    // workflow's, every parallel report but the first would fail on a token it never meant to move.
    [TestMethod]
    public async Task GroupExecutionsOfOneAttempt_SaveFromTwoContexts_WithoutMovingEachOtherOrTheWorkflow()
    {
        var workflow = CheckConnectionWorkflow.For(GitAndOciToken(), _actorId);
        var attempt = workflow.LatestAttempt!;
        var git = new GroupExecution(
            workflow, attempt, workflow.FindGroup(GroupKeys.SourceAccess(BlueprintArtifactSourceType.Git))!, _actorId);
        var oci = new GroupExecution(
            workflow, attempt, workflow.FindGroup(GroupKeys.SourceAccess(BlueprintArtifactSourceType.Oci))!, _actorId);
        new WorkflowRepository(_database.Context).Add(workflow);
        new GroupExecutionRepository(_database.Context).Add(git);
        new GroupExecutionRepository(_database.Context).Add(oci);
        await _database.Context.SaveChangesAsync();
        var token = workflow.ConcurrencyToken;

        await using var ending = _database.NewContext();
        await using var first = _database.NewContext();
        await using var second = _database.NewContext();
        await using var stale = _database.NewContext();
        var stored = (await new WorkflowRepository(ending).GetAsync(workflow.Id))!;
        var gitReport = (await new GroupExecutionRepository(first).GetAsync(git.Id))!;
        var ociReport = (await new GroupExecutionRepository(second).GetAsync(oci.Id))!;
        var gitLate = (await new GroupExecutionRepository(stale).GetAsync(git.Id))!;

        gitReport.StartStep(StepKeys.Probe, null);
        gitReport.CompleteStep(StepKeys.Probe, new ProbeSourceAccessReport(VerificationStatus.Reachable, null), null);
        ociReport.StartStep(StepKeys.Probe, null);
        ociReport.FailStep(StepKeys.Probe, "ghcr.io did not answer.", null);
        await first.SaveChangesAsync();
        await second.SaveChangesAsync();
        stored.EndAttempt(attempt.Sequence, AttemptStatus.Failed, "ghcr.io did not answer.", _actorId);
        await ending.SaveChangesAsync();

        // Still asked, all the same: a writer of the same execution that read it before the first saved loses.
        gitLate.StartStep(StepKeys.Probe, null);
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());

        await using var reading = _database.NewContext();
        var read = (await new WorkflowRepository(reading).GetAsync(workflow.Id))!;
        var groups = await new GroupExecutionRepository(reading).ListForAttemptAsync(workflow.Id, attempt.Sequence);

        Assert.AreEqual(token + 1, read.ConcurrencyToken);
        Assert.AreEqual(AttemptStatus.Failed, read.LatestAttempt!.Status);
        Assert.AreEqual(StepStatus.Succeeded, groups.Single(execution => execution.Id == git.Id).Status);
        Assert.AreEqual(StepStatus.Failed, groups.Single(execution => execution.Id == oci.Id).Status);
    }

    // ── Builders ──

    /// <summary>A token registered in the Portal for git and OCI sources: a group for who it is, and one per use.</summary>
    private Credential GitAndOciToken()
    {
        var credential = Credential.Register(
            QualifiedName.In("platform", "github-acme"), new HttpsTokenIdentity("x-access-token", "https://github.com"),
            new ProtectedSecret("ciphertext", "test", DateTimeOffset.UtcNow), _ownerId, null, _actorId);
        credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, ["https://github.com/acme"], _actorId);
        credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Oci, ["ghcr.io/acme"], _actorId);
        return credential;
    }

    /// <summary>A GitHub App the installation declares for its repositories and its directory.</summary>
    private Credential DirectoryApp()
    {
        var app = Credential.Declare(
            "github", QualifiedName.In("platform", "github"), new GitHubAppIdentity("123456"), _ownerId, null, null);
        app.Reconcile(app.Name, new GitHubAppIdentity("123456"), app.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>
            {
                [BlueprintArtifactSourceType.Git] = ["https://github.com/acme"]
            },
            directory: true, notifications: false, mail: false, null);
        return app;
    }

    private BlueprintVersion PublishedVersion() =>
        TestData.Blueprint(_ownerId, _actorId)
            .PublishNewVersion("1.0.0", TestData.Source("sha256:abc"), null, null, null, null, null, _actorId);

    private static ProvisionStepGroup AGroup(
        BlueprintToolType tool = BlueprintToolType.Terraform, string slot = "eu", EntityRef? instance = null) =>
        new(InstanceType.Slot,
            instance ?? EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()),
            EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7()), slot,
            tool, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            null, null);

    private static readonly EntityRef PreviewedEnvironment =
        EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    /// <summary>A preview's group of a slot of <paramref name="environment"/>: reached as it is made.</summary>
    private static PreviewStepGroup APreview(EntityRef environment, string slot = "eu", EntityRef? instance = null) =>
        new(InstanceType.Slot,
            instance ?? EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()),
            environment, slot, BlueprintToolType.Terraform,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()));

    /// <summary>A published version's provision of one foundation, whose gate waits for its turn.</summary>
    /// <summary>
    /// A resource's release along a path: it enters one environment and deploys there, and leaves another, taking its
    /// placement away.
    /// </summary>
    private ReleaseWorkflow APathRelease()
    {
        var specVersion = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.InstanceSpecVersion, Guid.CreateVersion7());
        var blueprintVersion = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());
        var staging = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var sandbox = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());

        var entering = DestinationStepGroup.Entering("staging", staging, "staging", isProduction: false, after: []);
        var deploy = ReleaseStepGroup.AtDestination(
            entering, InstanceType.Resource, "eu", BlueprintToolType.Terraform, blueprintVersion, null, specVersion);
        var leaving = DestinationStepGroup.Leaving(sandbox, "sandbox");
        var teardown = TeardownStepGroup.Departing(
            leaving, InstanceType.Resource,
            EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
            "default", BlueprintToolType.Terraform, blueprintVersion, null, specVersion,
            grace: null, snapshotBeforeDestroy: false);

        return ReleaseWorkflow.AlongPath(
            EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()),
            specVersion,
            [
                entering,
                deploy,
                DestinationStepGroup.Exiting(entering, "staging", [deploy.Key]),
                leaving,
                teardown,
                DestinationStepGroup.Exiting(leaving, "sandbox", [teardown.Key])
            ],
            _actorId,
            "checkout/orders-db-1-0-0");
    }

    private static ProvisionWorkflow AVersionsProvision()
    {
        var environment = EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.Environment, Guid.CreateVersion7());

        return ProvisionWorkflow.ForVersion(
            environment,
            [
                new ProvisionStepGroup(
                    InstanceType.Foundation,
                    EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()),
                    environment, "eu", BlueprintToolType.Terraform,
                    EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
                    EntityRef.To(Domain.Aggregates.Delivery.DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
                    specVersionRef: null)
            ],
            publishedById: null);
    }

    private GroupExecution Completed(GroupExecution execution)
    {
        // A group behind a gate is reached once the gate passes; reached here so every step can do its work.
        execution.Reach(_actorId);

        foreach (var step in execution.Steps)
        {
            execution.StartStep(step.StepKey, _actorId);
            execution.CompleteStep(step.StepKey, ReportFor(step.Type), _actorId);
        }

        return execution;
    }

    private static readonly Guid ResolvedTarget = Guid.CreateVersion7();

    private static StepReport ReportFor(WorkflowStepType type) => type switch
    {
        WorkflowStepType.ProbeTarget => new ProbeTargetReport(VerificationStatus.Reachable, null),
        WorkflowStepType.VerifyIdentity => new VerifyIdentityReport(VerificationStatus.Reachable, "signed in", "lembos[bot]"),
        WorkflowStepType.ProbeSourceAccess => new ProbeSourceAccessReport(VerificationStatus.Unauthorized, "403 from github.com"),
        WorkflowStepType.ReadDirectory => new ReadDirectoryReport(VerificationStatus.Reachable, "42 people"),
        WorkflowStepType.FetchArtifact => new FetchArtifactReport(BlueprintVersionAvailability.Available, null, "sha256:abc"),
        WorkflowStepType.ReadInterface => new ReadInterfaceReport(SourceInterfaceState.Read, null, Inputs: 3, Outputs: 1),
        WorkflowStepType.RecordInterface => new RecordInterfaceReport(Recorded: 1, Batches: 1),
        WorkflowStepType.ImportInterface => new ImportInterfaceReport(Imported: false, "Nothing was imported: the source changed."),
        WorkflowStepType.ResolveConfiguration => new ResolveConfigurationReport(
            EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, ResolvedTarget),
            new TerraformContext(new S3State(TargetKey.Parse("aws")), "env/eu/slot", [])),
        WorkflowStepType.Init => new InitReport(),
        WorkflowStepType.Plan => new PlanReport(HasChanges: true, Add: 1, Change: null, Destroy: 0, Fingerprint: "sha256:plan"),
        WorkflowStepType.Render => new RenderReport(),
        WorkflowStepType.Diff => new DiffReport(HasChanges: true, ObjectsChanged: 3, Fingerprint: "sha256:diff"),
        WorkflowStepType.Apply => new ApplyReport(),
        WorkflowStepType.ReadOutputs => new ReadOutputsReport(["endpoint", "password"], ["password"]),
        WorkflowStepType.Upgrade => new UpgradeReport(),
        WorkflowStepType.ReadStatus => new ReadStatusReport(["url"], []),
        WorkflowStepType.AwaitGrace => new AwaitGraceReport(new DateTimeOffset(2026, 11, 12, 9, 30, 0, TimeSpan.Zero)),
        WorkflowStepType.Destroy => new DestroyReport(),
        WorkflowStepType.CheckDrift => new DriftReport(
            [new DriftedResource("aws_s3_bucket.logs", DriftChange.Changed, ["acl"], """{"acl":"private"}""", """{"acl":"public-read"}""")],
            Omitted: 1,
            Unchanged: [new UnchangedResource("aws_kms_key.this", """{"enabled":true}""")]),
        WorkflowStepType.Uninstall => new UninstallReport(),
        WorkflowStepType.Decommission => new DecommissionReport(StateVersionsDeleted: 4),
        WorkflowStepType.AwaitEmpty => new AwaitEmptyReport(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), Standing: 2),
        WorkflowStepType.AwaitQueue => new AwaitQueueReport(Ahead: 0, Busy: 0, Waited: true),
        WorkflowStepType.AwaitDestination => new AwaitDestinationReport(ReleaseQueueDiscipline.InOrder, Behind: ResolvedTarget),
        WorkflowStepType.ExitDestination => new ExitDestinationReport(Deployed: 1, TakenAway: 0),
        WorkflowStepType.EvaluatePolicy => new EvaluatePolicyReport(
            [PolicyEvaluationPhase.PlanTime, PolicyEvaluationPhase.PreDeploy],
            [
                new PolicyEvaluation(ResolvedTarget, ResolvedTarget, "Tagged", PolicyEvaluationPhase.PlanTime,
                    PolicyEnforcement.Enforce, "tags.owner is present", PolicyOutcome.Fail, "No owner tag."),
                new PolicyEvaluation(ResolvedTarget, ResolvedTarget, "Four eyes", PolicyEvaluationPhase.PreDeploy,
                    PolicyEnforcement.Enforce, "a second person agrees", PolicyOutcome.Pass, null, requiredApprovals: 1,
                    approverScope: ApproverScope.OwningGroupAndAbove)
            ],
            new PolicyApprovals(
                [new ApprovalRequirement(ResolvedTarget, "Four eyes", 1, ApproverScope.OwningGroupAndAbove)],
                [new StepApproval(ResolvedTarget, ResolvedTarget, new DateTimeOffset(2026, 11, 8, 9, 30, 0, TimeSpan.Zero), "Looks right.")])),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };
}
