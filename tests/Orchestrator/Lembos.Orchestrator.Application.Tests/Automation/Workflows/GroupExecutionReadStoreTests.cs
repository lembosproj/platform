using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// What pages read of group executions without reading a workflow: the work failing in somebody's subjects, the latest
/// at an instance, and what a deployment published.
/// </summary>
[TestClass]
public class GroupExecutionReadStoreTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>A provision of the scenario's resource at <paramref name="placement"/>, ended as <paramref name="how"/> says.</summary>
    private async Task<GroupExecution> EndedAsync(DeliveryScenario scenario, WorkloadInstance placement, StepStatus how)
    {
        var group = new ProvisionStepGroup(
            InstanceType.Resource, placement.ToRef(), scenario.Environment.ToRef(), scenario.SlotName,
            BlueprintToolType.Terraform, scenario.BlueprintVersionRef(), environmentVersionRef: null, specVersionRef: null);
        var workflow = ProvisionWorkflow.For(scenario.Resource.ToRef(), [group], scenario.ActorId);
        var execution = new GroupExecution(workflow, workflow.LatestAttempt!, workflow.InstanceStepGroups.Single(), scenario.ActorId);

        if (how == StepStatus.Failed)
            execution.FailStep(execution.Steps.First().StepKey, "The plan failed.", null);

        foreach (var step in execution.Steps.Where(step => !step.IsEnded).ToList())
            execution.SkipStep(step.StepKey, "Not needed.", null);

        _database.Context.Workflows.Add(workflow);
        _database.Context.GroupExecutions.Add(execution);
        await _database.Context.SaveChangesAsync();
        return execution;
    }

    private async Task<WorkloadInstance> PlacedAsync(DeliveryScenario scenario)
    {
        var placement = WorkloadInstance.For(
            InstanceType.Resource, scenario.Resource.ToRef(), scenario.Environment.ToRef(), scenario.SlotInstance.Id,
            scenario.SlotName, new DesiredState(scenario.BlueprintVersionRef(), null, null, null, null), scenario.OwnerId,
            scenario.ActorId);

        _database.Context.WorkloadInstances.Add(placement);
        await _database.Context.SaveChangesAsync();
        return placement;
    }

    // Why: a deployment and a state lock name the work behind them by its id. Answered for another id, or missing one
    // that exists, the page would open the wrong work, or say the work is gone while it runs.
    [TestMethod]
    public async Task GetSummaries_AnswersEachIdAskedFor_AndNothingElse()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlacedAsync(scenario);
        var failed = await EndedAsync(scenario, placement, StepStatus.Failed);
        var passed = await EndedAsync(scenario, placement, StepStatus.Succeeded);

        await using var reading = _database.NewContext();

        // When
        var summaries = await new GroupExecutionReadStore(reading).GetSummariesAsync([failed.Id, Guid.CreateVersion7()]);

        // Then
        Assert.HasCount(1, summaries);
        Assert.AreEqual(failed.Id, summaries[failed.Id].Id);
        Assert.AreEqual(placement.Id, summaries[failed.Id].InstanceId);
        Assert.IsFalse(summaries.ContainsKey(passed.Id));
    }

    // Why: a failure followed by a success at the same instance is history. Listing it would teach readers to ignore the
    // list.
    [TestMethod]
    public async Task AFailureSomethingHasSucceededOverSince_IsNotFailing()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlacedAsync(scenario);
        await EndedAsync(scenario, placement, StepStatus.Failed);
        await EndedAsync(scenario, placement, StepStatus.Succeeded);

        // When
        await using var reading = _database.NewContext();
        var failing = await new GroupExecutionReadStore(reading).ListFailingAsync([scenario.OwnerId], 50);

        // Then
        Assert.IsEmpty(failing);
    }

    // Why: the last work at an instance failing is what needs somebody: it is listed, named, and says why.
    [TestMethod]
    public async Task TheLastWorkAtAnInstanceFailing_IsFailing_WithItsSubjectAndWhy()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlacedAsync(scenario);
        await EndedAsync(scenario, placement, StepStatus.Succeeded);
        var failed = await EndedAsync(scenario, placement, StepStatus.Failed);

        // When
        await using var reading = _database.NewContext();
        var store = new GroupExecutionReadStore(reading);
        var failing = (await store.ListFailingAsync([scenario.OwnerId], 50)).Single();

        // Then
        Assert.AreEqual(failed.Id, failing.Id);
        Assert.AreEqual(scenario.Resource.Name.ToString(), failing.SubjectName);
        Assert.AreEqual(scenario.Environment.Name.ToString(), failing.EnvironmentName);
        Assert.AreEqual("The plan failed.", failing.Error);
        Assert.IsEmpty(await store.ListFailingAsync([Guid.CreateVersion7()], 50));
        Assert.AreEqual(failed.Id, (await store.GetLatestAtAsync([placement.Id]))[placement.Id].Id);
    }

    // Why: a preview answers a question about a draft. Its failing is the answer, not a problem at the instance, and it
    // is not the last work there.
    [TestMethod]
    public async Task APreview_IsNeitherFailingNorTheLastWork()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var (preview, execution) = scenario.NewSlotPreview();
        execution.FailStep(execution.Steps.First().StepKey, "The plan failed.", null);

        foreach (var step in execution.Steps.Where(step => !step.IsEnded).ToList())
            execution.SkipStep(step.StepKey, "Not needed.", null);

        _database.Context.Workflows.Add(preview);
        _database.Context.GroupExecutions.Add(execution);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var store = new GroupExecutionReadStore(reading);

        // Then
        Assert.IsEmpty(await store.ListFailingAsync([scenario.OwnerId], 50));
        Assert.IsFalse((await store.GetLatestAtAsync([scenario.SlotInstance.Id])).ContainsKey(scenario.SlotInstance.Id));
    }

    // Why: a preview is left out before the newest work is picked. Picked first, a preview made since would hide the last
    // work: the instance would read as never worked on, and its failure would leave the list.
    [TestMethod]
    public async Task APreviewMadeSince_DoesNotHideTheLastWork()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlacedAsync(scenario);
        await EndedAsync(scenario, placement, StepStatus.Succeeded);
        var failed = await EndedAsync(scenario, placement, StepStatus.Failed);
        var preview = await EndedAsync(scenario, placement, StepStatus.Succeeded);
        await _database.Context.GroupExecutions.Where(execution => execution.Id == preview.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(execution => execution.GroupType, StepGroupType.Preview));

        // When
        await using var reading = _database.NewContext();
        var store = new GroupExecutionReadStore(reading);

        // Then
        Assert.AreEqual(failed.Id, (await store.GetLatestAtAsync([placement.Id]))[placement.Id].Id);
        Assert.AreEqual(failed.Id, (await store.ListFailingAsync([scenario.OwnerId], 50)).Single().Id);
    }

    // Why: the newest is picked per instance. Picked across all of them, only one placement on a page would show its work.
    [TestMethod]
    public async Task EachInstance_HasItsOwnLatestWork()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlacedAsync(scenario);
        await EndedAsync(scenario, placement, StepStatus.Succeeded);
        var latest = await EndedAsync(scenario, placement, StepStatus.Succeeded);
        var other = await EndedAsync(scenario, scenario.Placement, StepStatus.Failed);

        // When
        await using var reading = _database.NewContext();
        var found = await new GroupExecutionReadStore(reading)
            .GetLatestAtAsync([placement.Id, scenario.Placement.Id, scenario.SlotInstance.Id]);

        // Then
        Assert.HasCount(2, found);
        Assert.AreEqual(latest.Id, found[placement.Id].Id);
        Assert.AreEqual(other.Id, found[scenario.Placement.Id].Id);
    }

    // Why: what a deployment published is shown with its group, but a sensitive value never crosses: its name does,
    // marked.
    [TestMethod]
    public async Task WhatADeploymentPublished_IsReadByTheGroupThatMadeIt_ASensitiveValueLeftOut()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlacedAsync(scenario);
        var made = await EndedAsync(scenario, placement, StepStatus.Succeeded);

        placement.RecordDeployment(
            new Deployment(
                EntityRef.To(AutomationEntityTypes.GroupExecution, made.Id), DateTimeOffset.UtcNow, scenario.BlueprintVersionRef(),
                BlueprintToolType.Terraform, new TerraformContext(TerraformState.Platform, "prod/default/checkout-db", []),
                scenario.ExecutionTarget.ToRef(), null, null, null, """{"url":"postgres://checkout-db","password":"hunter2"}""",
                ["password"]),
            rollsBack: false, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var outputs = (await new GroupExecutionReadStore(reading).GetOutputsMadeByAsync([made.Id]))[made.Id];

        // Then
        Assert.AreEqual("\"postgres://checkout-db\"", outputs.Single(output => output.Name == "url").Json);
        var password = outputs.Single(output => output.Name == "password");
        Assert.IsTrue(password.Sensitive);
        Assert.IsNull(password.Json);
    }
}
