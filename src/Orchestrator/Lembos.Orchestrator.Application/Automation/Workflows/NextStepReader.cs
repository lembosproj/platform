using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>What to do next about work that ended short, or about a placement that is not as it should be (ADR012).</summary>
public enum NextStepAction
{
    /// <summary>Redeploy the spec version in force at one placement. It makes no new version.</summary>
    Redeploy = 1,

    /// <summary>Open the next attempt of the work, which keeps what passed.</summary>
    Retry = 2,

    /// <summary>
    /// Import what stands outside the tool's state, each resource as its own row says: by a retry of the work that found
    /// it, or by redeploying the version where a drift check found it.
    /// </summary>
    Adopt = 3,

    /// <summary>Lembos offers nothing. The reason says why, and what a person may do instead.</summary>
    None = 4
}

/// <summary>
/// The one next step for a run that ended short, or for a placement: what it is, what it does, why, and whether people
/// must approve it (ADR012).
/// </summary>
/// <param name="Effect">What it does, in a sentence; null where nothing is offered.</param>
/// <param name="Reason">Why it is the next step, or why nothing is offered.</param>
/// <param name="NeedsApproval">
/// Whether policy, asked now, wants people to approve it. An earlier approval never counts: the step makes a new plan.
/// </param>
/// <param name="WorkflowId">The work whose next attempt it opens; null where it opens none.</param>
/// <param name="InstanceId">The placement whose version it redeploys; null where it runs none.</param>
/// <param name="Resources">What stands outside the tool's state, each with what to do about it.</param>
public sealed record NextStepAdviceDto(
    NextStepAction Action,
    string? Effect,
    string Reason,
    bool NeedsApproval,
    Guid? WorkflowId,
    Guid? InstanceId,
    IReadOnlyList<NextStepDto> Resources)
{
    internal static NextStepAdviceDto Nothing(string reason) =>
        new(NextStepAction.None, null, reason, NeedsApproval: false, null, null, []);
}

/// <summary>
/// Decides the next step for a run and for a placement (ADR012). It is the one rule: a run's page, a placement's page and
/// an agent read the same answer, and each action's command refuses by the same checks.
/// </summary>
public sealed class NextStepReader(
    IGroupExecutionReader executions,
    IWorkflowReader workflows,
    IWorkloadInstanceReader workloadInstances,
    IEnvironmentReader environments,
    RedeployCheck redeploy,
    InstancePolicyCheck policy,
    PromotionPolicyCheck promotionPolicy)
{
    // ── A run ──

    /// <summary>
    /// The next step for <paramref name="workflow"/> after its latest attempt. Null while it runs, and where it succeeded
    /// and left nothing to do.
    /// </summary>
    /// <param name="ran">The latest attempt's group executions.</param>
    internal async ValueTask<NextStepAdviceDto?> OfRunAsync(
        InstanceWorkflow workflow, IReadOnlyList<GroupExecution> ran, CancellationToken ct)
    {
        switch (workflow.LatestAttempt?.Status)
        {
            case null or AttemptStatus.Running:
                return null;

            // A drift check that found drift ended well, and what it found is what there is to act on.
            case AttemptStatus.Succeeded:
                return workflow is DriftCheckWorkflow check
                       && await workloadInstances.GetAsync(check.Check.RequireInstance().Id, ct) is { CurrentDrift: { FoundDrift: true } drift } checkedHere
                       && ran.Any(execution => execution.Id == drift.MadeBy.Id)
                    ? await OfInstanceAsync(checkedHere.Id, ct)
                    : null;
        }

        if (await RetryRefusalAsync(workflow, ct) is { } refusal)
            return NextStepAdviceDto.Nothing(refusal);

        if (await OvertakenAsync(workflow, ran, ct) is { } overtaken)
            return NextStepAdviceDto.Nothing(overtaken);

        if (await InstanceWorkflowStarter.RetryBlockedAsync(policy, workflow, ct) is { } refused)
            return NextStepAdviceDto.Nothing(refused);

        var (needsApproval, blocked) = await ApprovalAsync(workflow, ran, ct);
        var resources = await ResourcesOfAsync(workflow, ran, ct);
        var (action, effect, reason) = ForRetry(workflow, resources);

        return new NextStepAdviceDto(
            action, effect, blocked is null ? reason : $"{reason} {blocked}", needsApproval, workflow.Id, InstanceId: null, resources);
    }

    /// <summary>Whether a retry of <paramref name="workflow"/> would be accepted now, apart from other work that holds an instance.</summary>
    internal async ValueTask<bool> CanRetryAsync(Workflow workflow, CancellationToken ct) =>
        workflow is InstanceWorkflow atInstances
        && workflow.LatestAttempt?.Status is not (null or AttemptStatus.Running or AttemptStatus.Succeeded)
        && await RetryRefusalAsync(atInstances, ct) is null;

    /// <summary>
    /// What to do about each resource the attempt found standing outside its tool's state, by the rule a retry refuses
    /// by, so a page never offers a choice the retry would refuse.
    /// </summary>
    internal async ValueTask<IReadOnlyList<NextStepDto>> ResourcesOfAsync(
        InstanceWorkflow workflow, IReadOnlyList<GroupExecution> ran, CancellationToken ct) =>
        Rows(await ResourcesOutsideState.OfAsync(
            workflow, ran.ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal), executions, ct));

    private static IReadOnlyList<NextStepDto> Rows(IEnumerable<ResourceOutsideState> found) =>
        [.. found.Select(resource => new NextStepDto(
            resource.GroupKey, resource.Address, resource.ExistingId, resource.Choice, resource.WhyNot))];

    /// <summary>Why work that ended short is not retried; null where it may be.</summary>
    private async ValueTask<string?> RetryRefusalAsync(InstanceWorkflow workflow, CancellationToken ct)
    {
        if (workflow.RetryRefusal() is { } refusal)
            return refusal;

        if (workflow.LatestAttempt?.Status == AttemptStatus.Superseded)
            return "A newer release replaced it. Nothing is left to do here.";

        // A version's provision is retried only while its version is in force; a later one is built by its own.
        if (workflow is ProvisionWorkflow { BuildsVersion: { } built }
            && (await environments.GetAsync(workflow.Subject.Id, ct))?.EffectiveVersion is var inForce
            && inForce?.Id != built.Id)
        {
            return inForce is null
                ? "The version it builds is no longer in force."
                : $"Version {inForce.VersionTag} is in force now, and its own provision builds it.";
        }

        if (workflow is ReleaseWorkflow { Redeploys: true } redeployed)
            return await redeploy.RetryRefusalAsync(redeployed, ct);

        // A teardown goes on only for a placement still being torn down.
        if (workflow is TeardownWorkflow)
        {
            foreach (var group in workflow.InstanceStepGroups)
            {
                if (await workloadInstances.GetAsync(group.RequireInstance().Id, ct) is { Lifecycle: not InstanceLifecycle.TearingDown })
                    return "Nothing was taken away, and the placement is kept. Ask for a new teardown to take it away.";
            }
        }

        return null;
    }

    /// <summary>
    /// Why other work leaves nothing to go on with: it holds an instance that a retry would need now, or it has run since
    /// at every instance where this work stopped.
    /// </summary>
    private async ValueTask<string?> OvertakenAsync(
        InstanceWorkflow workflow, IReadOnlyList<GroupExecution> ran, CancellationToken ct)
    {
        var byKey = ran.ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal);
        var again = workflow.InstanceStepGroups
            .Where(group => !InstanceWorkflowStarter.CarriesOver(workflow, group, byKey))
            .ToList();

        foreach (var group in again.Where(group => group.InstanceRef is not null && !InstanceWorkflowStarter.WaitsForItsTurn(workflow)))
        {
            if (await InstanceWorkflowStarter.RefusalAtAsync(
                    executions, group.RequireInstance().Id, $"slot '{group.SlotName}'", ct) is { } busy)
            {
                return busy;
            }
        }

        // A check and a preview change nothing, so later work never takes their place.
        if (workflow is DriftCheckWorkflow or DraftVersionPreviewWorkflow)
            return null;

        var stopped = again.Select(group => byKey.GetValueOrDefault(group.Key))
            .OfType<GroupExecution>()
            .Where(execution => execution is { IsReached: true, InstanceId: not null })
            .ToList();

        foreach (var execution in stopped)
        {
            if (!(await EndedWorkAsync(execution.InstanceId!.Value, ct)).Any(other =>
                    other.WorkflowId != workflow.Id && other.EndedAt > execution.EndedAt))
            {
                return null;
            }
        }

        return stopped.Count > 0 ? "Other work has run there since, so nothing is left to do here." : null;
    }

    /// <summary>The work that ended at an instance, without what changes nothing there: a drift check and a preview.</summary>
    private async ValueTask<IReadOnlyList<GroupExecution>> EndedWorkAsync(Guid instanceId, CancellationToken ct) =>
        [.. (await executions.ListEndedAtAsync(instanceId, ct))
            .Where(execution => execution is { IsReached: true, GroupType: not (StepGroupType.DriftCheck or StepGroupType.Preview) })];

    private static (NextStepAction Action, string Effect, string Reason) ForRetry(
        InstanceWorkflow workflow, IReadOnlyList<NextStepDto> resources)
    {
        var ended = workflow.LatestAttempt?.Status switch
        {
            AttemptStatus.Rejected => "A person said no to it, so it did not finish.",
            AttemptStatus.Cancelled => "It was cancelled before it finished.",
            _ => "It failed before it finished."
        };

        if (workflow is TeardownWorkflow)
        {
            return (NextStepAction.Retry,
                "Goes on with the teardown, and keeps what has already finished.",
                "The teardown stopped before everything was taken away.");
        }

        if (resources.Any(resource => resource.Choice is AdoptionChoice.Adopt or AdoptionChoice.RetryOrReplace))
        {
            return (NextStepAction.Adopt,
                "Imports what already stands into the tool's state, and runs the work again.",
                "An earlier run made resources that the tool's state does not know.");
        }

        if (resources.Count > 0)
        {
            return (NextStepAction.Retry,
                "Runs again what did not pass.",
                "Something that Lembos did not make stands where it would make a resource. Remove it first, or import it by hand.");
        }

        return (NextStepAction.Retry,
            workflow switch
            {
                DriftCheckWorkflow => "Checks for drift again. It changes nothing.",
                DraftVersionPreviewWorkflow => "Plans the draft version again. It changes nothing.",
                _ => "Runs again what did not pass, and keeps what did."
            },
            ended);
    }

    /// <summary>
    /// What policy says now of everything a retry would run again: whether it asks people to approve any of it, and what
    /// it blocks.
    /// </summary>
    private async ValueTask<(bool NeedsApproval, string? Blocked)> ApprovalAsync(
        InstanceWorkflow workflow, IReadOnlyList<GroupExecution> ran, CancellationToken ct)
    {
        var byKey = ran.ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal);
        List<PolicyEvaluationPhase> asked = [];
        List<PolicyEvaluation> verdicts = [];

        foreach (var group in workflow.Groups.Where(group => !InstanceWorkflowStarter.CarriesOver(workflow, group, byKey)))
        {
            if (group is InstanceStepGroup instanceGroup)
            {
                var (phases, found) = await JudgeAsync(workflow, instanceGroup, ct);
                asked.AddRange(phases);
                verdicts.AddRange(found);
            }
            else if (group is DestinationStepGroup { Exits: false, Leaves: false } destination
                     && workflow is ReleaseWorkflow release
                     && await environments.GetAsync(destination.EnvironmentRef.Id, ct) is { } environment)
            {
                asked.Add(PromotionPolicyCheck.Phase);
                verdicts.AddRange(await policy.RecordedAsync(await promotionPolicy.DecideAsync(release, environment, ct), ct));
            }
        }

        return Summarize(asked, verdicts);
    }

    /// <summary>
    /// The verdicts that <paramref name="group"/>'s policy step would get now. None for a group with no policy step,
    /// which changes nothing.
    /// </summary>
    private async ValueTask<(IReadOnlyList<PolicyEvaluationPhase> Asked, List<PolicyEvaluation> Verdicts)> JudgeAsync(
        InstanceWorkflow workflow, InstanceStepGroup group, CancellationToken ct)
    {
        if (group.Steps.All(step => step.Key != InstanceWorkflow.Keys.Policy))
            return ([], []);

        var checkpoints = workflow.PolicyCheckpointsOf(group.Key, InstanceWorkflow.Keys.Policy);
        var facts = InstanceFacts.Of(workflow, group, resolved: null);
        List<PolicyEvaluation> verdicts = [];

        foreach (var checkpoint in checkpoints)
            verdicts.AddRange(await policy.EvaluateAtAsync(facts, checkpoint, ct));

        return (checkpoints, verdicts);
    }

    private static (bool NeedsApproval, string? Blocked) Summarize(
        IEnumerable<PolicyEvaluationPhase> asked, IEnumerable<PolicyEvaluation> verdicts)
    {
        var judged = new EvaluatePolicyReport([.. asked.Distinct()], [.. verdicts.Distinct()]);

        return (judged.Asks.Count > 0, judged.Blocks ? judged.BlockedBecause : null);
    }

    // ── A placement ──

    /// <summary>
    /// The next step for a placement. Null while work is open there, where it stands as Lembos left it, and where no
    /// placement has the id.
    /// </summary>
    internal async ValueTask<NextStepAdviceDto?> OfInstanceAsync(Guid instanceId, CancellationToken ct)
    {
        if (await workloadInstances.GetAsync(instanceId, ct) is not { } instance
            || (await executions.ListOpenAtAsync(instanceId, ct)).Any(execution => execution.IsReached))
        {
            return null;
        }

        var latest = (await EndedWorkAsync(instanceId, ct)).MaxBy(execution => execution.EndedAt);

        if (latest is { HasPassed: false } && await workflows.GetAsync(latest.WorkflowId, ct) is InstanceWorkflow workflow)
        {
            if (workflow.LatestAttempt is not { IsRunning: false } attempt)
                return null;

            if (await CanRetryAsync(workflow, ct))
            {
                var ran = await executions.ListForAttemptAsync(workflow.Id, attempt.Sequence, ct);
                var advice = await OfRunAsync(workflow, ran, ct);

                return advice is null ? null : OnlyHere(advice, workflow, latest.GroupKey);
            }
        }

        if (instance.Lifecycle == InstanceLifecycle.TearingDown && latest is { HasPassed: false, GroupType: StepGroupType.Teardown })
        {
            return NextStepAdviceDto.Nothing(
                "The teardown stopped and cannot be retried. Keep the placement first. Then ask for a new teardown, if it "
                + "should still go.");
        }

        return await OfPlacementAsync(instance, latest is { HasPassed: false, GroupType: not StepGroupType.Teardown }, ct);
    }

    /// <summary><paramref name="advice"/>, with only the resources that this placement's own group found.</summary>
    private static NextStepAdviceDto OnlyHere(NextStepAdviceDto advice, InstanceWorkflow workflow, string groupKey)
    {
        List<NextStepDto> here = [.. advice.Resources.Where(resource => resource.GroupKey == groupKey)];

        if (here.Count == advice.Resources.Count)
            return advice;

        var (action, effect, reason) = ForRetry(workflow, here);

        return advice with { Action = action, Effect = effect, Reason = reason, Resources = here };
    }

    /// <summary>The next step by how the placement stands, once no work there is left to go on with.</summary>
    /// <param name="leftUnfinished">Whether the last work here that builds it did not finish, and cannot be retried.</param>
    private async ValueTask<NextStepAdviceDto?> OfPlacementAsync(
        WorkloadInstance instance, bool leftUnfinished, CancellationToken ct)
    {
        var drift = instance.HasDrifted && await executions.GetAsync(instance.CurrentDrift!.MadeBy.Id, ct) is { } check ? check : null;
        var report = drift?.Steps.Select(step => step.Report).OfType<DriftReport>().FirstOrDefault();

        // An object the chart does not install is nothing its version can put back.
        if (report is { Omitted: 0 } && report.Drifted.All(resource => resource.Change == DriftChange.Extra))
        {
            return NextStepAdviceDto.Nothing(
                "The cluster has objects marked as this release's that its chart does not install. Running the version "
                + "again leaves them there. Remove them by hand if nothing needs them.");
        }

        List<string> unknown = [.. (report?.Drifted ?? [])
            .Where(resource => resource is { Change: DriftChange.OutsideState, ExistingId: null })
            .Select(resource => $"'{resource.Address}'")];

        if (unknown.Count > 0)
        {
            return NextStepAdviceDto.Nothing(
                $"The state no longer records {string.Join(", ", unknown)}, and Lembos does not know the ID to import by. "
                + "Import by hand first: redeploying the version would make a second one.");
        }

        if (WhyRedeploy(instance, report, leftUnfinished) is not var (effect, reason))
            return null;

        var (refusal, run) = await redeploy.CheckAsync(instance, ct);

        if (run is null)
            return NextStepAdviceDto.Nothing(refusal!);

        // The run as it would be made, which policy reads its facts from. It is not kept.
        var asked = ReleaseWorkflow.Redeploy(instance.SubjectRef, run.Group, createdById: null);
        var (phases, verdicts) = await JudgeAsync(asked, run.Group, ct);
        var (needsApproval, blocked) = Summarize(phases, verdicts);

        if (blocked is not null)
            return NextStepAdviceDto.Nothing(blocked);

        var adopted = drift is null ? [] : Rows(ResourcesOutsideState.FoundBy(drift));

        return adopted.Count > 0
            ? new NextStepAdviceDto(
                NextStepAction.Adopt,
                "Imports what stands outside the state, and redeploys the version in force. It makes no new version.",
                "The state no longer records resources that the latest deployment left here.",
                needsApproval, WorkflowId: null, instance.Id, adopted)
            : new NextStepAdviceDto(NextStepAction.Redeploy, effect, reason, needsApproval, WorkflowId: null, instance.Id, []);
    }

    /// <summary>What redeploying the version does for a placement that stands like this; null where nothing is missing.</summary>
    private static (string Effect, string Reason)? WhyRedeploy(
        WorkloadInstance instance, DriftReport? drift, bool leftUnfinished) => instance switch
        {
            { Lifecycle: InstanceLifecycle.TornDown } =>
                ("Redeploys the version in force, and makes what it needs here. It makes no new version.",
                    "It was torn down, and the version in force still places it here."),
            { Lifecycle: InstanceLifecycle.Live, HasDrifted: true } when drift is { FoundAllGone: true } =>
                ("Redeploys the version in force, and makes what was deleted. It makes no new version.",
                    "Everything that was deployed here was deleted outside Lembos."),
            { Lifecycle: InstanceLifecycle.Live, HasDrifted: true } =>
                ("Redeploys the version in force, and puts back what changed. It makes no new version.",
                    "What is deployed here was changed outside Lembos."),
            { Lifecycle: InstanceLifecycle.Pending } when leftUnfinished =>
                ("Redeploys the version in force, and makes what it needs here. It makes no new version.",
                    "The last run here did not finish, so nothing is deployed."),
            { Lifecycle: InstanceLifecycle.Live, VersionsDiffer: true } when leftUnfinished =>
                ("Redeploys the version in force here. It makes no new version.",
                    "The last run here did not finish, so an earlier version is still deployed."),
            _ => null
        };
}
