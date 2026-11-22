using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;
using Lembos.ServiceDefaults.Temporal;
using Microsoft.Extensions.Logging.Abstractions;
using Temporalio.Converters;
using Temporalio.Testing;
using static Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups.InstanceStepGroupAnswers;

namespace Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups;

/// <summary>
/// How the halves work a teardown group (ADR012): its tool plans and takes away what stands at the instance in the
/// steps the Orchestrator laid out for a teardown, and the Orchestrator's own steps are left to it.
/// </summary>
/// <remarks>
/// A teardown destroys. A wrong decision here takes away something nobody approved, or records an instance as standing
/// after its workload is gone.
/// </remarks>
[TestClass]
public sealed class InstanceStepGroupTeardownTests
{
    private static readonly InstanceStepGroupRequest Request = new(Guid.CreateVersion7(), 1, Guid.CreateVersion7());

    /// <summary>A teardown group planned and passed by policy, its change standing as given.</summary>
    private static GetInstanceStepGroup_WorkflowAttempt_Executions_Steps_StepExecution[] Approved(
        BlueprintToolType tool, StepStatus changing) =>
        TeardownSteps(
            tool,
            (StepKeys.Resolve, StepStatus.Succeeded),
            (StepKeys.Init, StepStatus.Succeeded),
            (StepKeys.PlanningStepOf(tool), StepStatus.Succeeded),
            (StepKeys.Policy, StepStatus.Succeeded),
            (StepKeys.ChangingStepOf(tool, teardown: true), changing));

    private static OrchestratorStandIn Holding(BlueprintToolType tool, StepStatus changing) =>
        new OrchestratorStandIn().Answer(
            nameof(IOrchestratorInternalClient.GetInstanceStepGroup),
            () => new GetInstanceStepGroupResult(TeardownAttempt(Request, Approved(tool, changing), tool)));

    // ── Its steps ──

    // Why: a teardown's change and the step after it have keys of their own. Looked up by the tool alone, the apply
    // half would find no apply or outputs step in a teardown, and stop with nothing taken away and the instance never
    // ended.
    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform), StepKeys.Destroy)]
    [DataRow(nameof(BlueprintToolType.Helm), StepKeys.Uninstall)]
    public void ATeardown_ChangesAndEndsTheInstance_InStepsOfItsOwn(string toolName, string changing)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);
        var group = ReadTeardown(Request, TeardownSteps(tool), tool)!;

        Assert.AreEqual(changing, StepKeys.ChangingStepOf(tool, teardown: true));
        Assert.AreEqual(StepKeys.Decommission, StepKeys.ReadingStepOf(tool, teardown: true));
        Assert.IsTrue(group.IsTeardown);
        Assert.AreEqual(changing, group.ChangingStep);
        Assert.AreEqual(StepKeys.Decommission, group.ReadingStep);
        Assert.AreEqual(StepKeys.PlanningStepOf(tool), group.PlanningStep);
    }

    // Why: a chart's teardown has no render step. Planned as an install is, the plan half would wait on a step that is
    // not there and never plan.
    [TestMethod]
    public void AChartsTeardown_PlansWithoutARender()
    {
        var group = ReadTeardown(
            Request,
            TeardownSteps(BlueprintToolType.Helm, (StepKeys.Resolve, StepStatus.Succeeded)),
            BlueprintToolType.Helm)!;

        Assert.AreSequenceEqual([StepKeys.Init, StepKeys.Diff], [.. group.PlanningSteps]);
        Assert.IsTrue(group.IsLeftToPlan);
    }

    // Why: the grace, the policy and the end of the instance are the Orchestrator's. A half that swept
    // the grace, or failed the end of the instance for its tool's failure, would move a step the Orchestrator owns.
    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform))]
    [DataRow(nameof(BlueprintToolType.Helm))]
    public void TheOrchestratorsSteps_AreLeftToIt(string toolName)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);
        var route = InstanceStepGroupRouting.Route(Request, ReadTeardown(Request, TeardownSteps(tool), tool))!;
        var planning = StepKeys.PlanningOf(tool, teardown: true);
        var changing = StepKeys.ChangingStepOf(tool, teardown: true);

        Assert.IsTrue(route.IsTeardown);
        Assert.IsFalse(route.Steps.Any(step => step.StepKey == StepKeys.Grace));
        Assert.AreSequenceEqual(
            [StepKeys.Resolve, .. planning, StepKeys.Policy], [.. route.PlanHalf.Select(step => step.StepKey)]);
        Assert.AreSequenceEqual([.. planning], [.. route.PlanningSteps.Select(step => step.StepKey)]);
        Assert.AreSequenceEqual(
            [changing, StepKeys.Decommission], [.. route.ApplyHalf.Select(step => step.StepKey)]);
        Assert.AreSequenceEqual([changing], [.. route.ApplyingSteps.Select(step => step.StepKey)]);
    }

    // ── What its work is prepared for ──

    // Why: the work request is what makes a module plan with -destroy, and leaves a chart unfetched. Prepared as an
    // install, a teardown's plan would show what an apply changes, and its approved apply would build again what was to
    // be destroyed.
    [TestMethod]
    public void ATeardownsWork_IsPreparedToDestroy()
    {
        (string, StepStatus) resolved = (StepKeys.Resolve, StepStatus.Succeeded);
        var teardown = ReadTeardown(Request, TeardownSteps(BlueprintToolType.Terraform, resolved))!;
        var provision = Read(Request, Steps(BlueprintToolType.Terraform, resolved))!;

        var destroys = InstanceStepGroupExecutor.WorkRequest(teardown, StepKeys.Init);
        var builds = InstanceStepGroupExecutor.WorkRequest(provision, StepKeys.Init);

        Assert.IsTrue(destroys.Destroy);
        Assert.IsFalse(destroys.IsPreview);
        Assert.IsFalse(builds.Destroy);
    }

    // Why: what the work installs is marked as its own instance's (ADR005). Marked with the slot it runs in, or with
    // nothing, a controller could not tell one placement's objects from another's in the same slot.
    [TestMethod]
    public void AWorksRequest_CarriesItsInstancesMark()
    {
        (string, StepStatus) resolved = (StepKeys.Resolve, StepStatus.Succeeded);
        var teardown = ReadTeardown(Request, TeardownSteps(BlueprintToolType.Terraform, resolved))!;

        var mark = InstanceStepGroupExecutor.WorkRequest(teardown, StepKeys.Init).Mark;

        Assert.AreEqual(teardown.Group.InstanceId, mark.InstanceId);
        Assert.AreEqual("resource", mark.Type);
    }

    // ── Its apply half ──

    // Why: when the plan found nothing left, the Orchestrator skips the destroy, and the instance must still end. A
    // half that stopped at the skipped step would leave the instance recorded as standing; one that sent the tool would
    // reach an account or a cluster for nothing.
    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform))]
    [DataRow(nameof(BlueprintToolType.Helm))]
    public async Task ATeardownWhoseChangeWasSkipped_OnlyEndsTheInstance(string toolName)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);
        var orchestrator = Holding(tool, StepStatus.Skipped);
        var routing = new InstanceStepGroupRouting(orchestrator.Client);
        var activity = new ActivityEnvironment();

        var route = await activity.RunAsync(() => routing.RouteApplyAsync(Request));
        var notEnded = await activity.RunAsync(() => routing.DecommissionAsync(route!));

        Assert.IsNotNull(route);
        Assert.IsFalse(route.ToolWorksInApplyHalf);
        Assert.IsNull(notEnded);
        Assert.AreSequenceEqual(
            [
                nameof(IOrchestratorInternalClient.GetInstanceStepGroup),
                nameof(IOrchestratorInternalClient.GetInstanceStepGroup),
                nameof(IOrchestratorInternalClient.DecommissionInstance)
            ],
            [.. orchestrator.Operations]);

        var asked = orchestrator.Sent<DecommissionInstanceInput>(
            nameof(IOrchestratorInternalClient.DecommissionInstance));

        Assert.HasCount(1, asked);
        Assert.AreEqual(Request.GroupExecutionId, asked[0].GroupExecutionId);
        Assert.AreEqual(StepKeys.Decommission, asked[0].StepKey);
    }

    // Why: the tool's activity can still start for such a group, routed before the change was skipped. It must then
    // prepare nothing and move no step: the change is not its to make any more.
    [TestMethod]
    public async Task ATeardownsTool_FindingItsChangeSkipped_PreparesNothing_AndMovesNoStep()
    {
        var orchestrator = Holding(BlueprintToolType.Terraform, StepStatus.Skipped);
        var halves = new InstanceStepGroupExecutor(
            orchestrator.Client, new WorkPreparer(orchestrator.Client, [], NullLogger<WorkPreparer>.Instance));
        var route = InstanceStepGroupRouting.Route(
            Request, ReadTeardown(Request, Approved(BlueprintToolType.Terraform, StepStatus.Pending)))!;
        var worked = false;

        var outcome = await halves.ApplyAsync<TerraformWorkContext>(
            route,
            (_, _, _, _, _) =>
            {
                worked = true;
                return Task.FromResult(true);
            },
            (_, _, _, _) =>
            {
                worked = true;
                return Task.FromResult(true);
            },
            CancellationToken.None);

        Assert.AreEqual(StepReasons.NothingToTakeAway, outcome.Summary);
        Assert.IsFalse(worked);
        Assert.AreSequenceEqual(
            [nameof(IOrchestratorInternalClient.GetInstanceStepGroup)], [.. orchestrator.Operations]);
    }

    // Why: a change still to make is the tool's, and the instance is ended only after it. Not sent to the tool, nothing
    // would be taken away, and the instance would never end.
    [TestMethod]
    public void ATeardownWhoseChangeIsLeft_IsSentToItsTool()
    {
        var route = InstanceStepGroupRouting.Route(
            Request,
            ReadTeardown(Request, Approved(BlueprintToolType.Helm, StepStatus.Pending), BlueprintToolType.Helm))!;

        Assert.IsTrue(route.ChangeIsLeft);
        Assert.IsTrue(route.ToolWorksInApplyHalf);
        Assert.AreEqual(PlatformWorkflows.HelmExecutionQueue, route.TaskQueue);
    }

    // Why: a destroy that failed, or that the Orchestrator refused, leaves what stood there standing. Ending the
    // instance then would record it as gone while its workload still runs.
    [TestMethod]
    [DataRow(nameof(StepStatus.Failed))]
    [DataRow(nameof(StepStatus.Pending))]
    public async Task AnInstance_IsNotEnded_UntilItsChangePassed(string changing)
    {
        var orchestrator = Holding(BlueprintToolType.Terraform, Enum.Parse<StepStatus>(changing));
        var routing = new InstanceStepGroupRouting(orchestrator.Client);
        var route = InstanceStepGroupRouting.Route(
            Request, ReadTeardown(Request, Approved(BlueprintToolType.Terraform, StepStatus.Pending)))!;

        var notEnded = await new ActivityEnvironment().RunAsync(() => routing.DecommissionAsync(route));

        Assert.AreEqual(StepReasons.NotReached, notEnded);
        Assert.DoesNotContain(nameof(IOrchestratorInternalClient.DecommissionInstance), orchestrator.Operations);
    }

    // Why: the apply half's workflow decides from the route whether to send the tool and whether to end the instance. A
    // route that lost either on its way through Temporal would take nothing away, or never end the instance.
    [TestMethod]
    public void ATeardownsRoute_SurvivesThePayloadConverter()
    {
        var route = InstanceStepGroupRouting.Route(
            Request, ReadTeardown(Request, Approved(BlueprintToolType.Terraform, StepStatus.Pending)))!;
        var converter = TemporalPayloads.DataConverter.PayloadConverter;

        var returned = converter.ToValue<InstanceStepGroupRoute>(converter.ToPayload(route));

        Assert.IsTrue(returned.IsTeardown);
        Assert.IsTrue(returned.ChangeIsLeft);
        Assert.AreSequenceEqual([.. route.Steps], [.. returned.Steps]);
    }
}
