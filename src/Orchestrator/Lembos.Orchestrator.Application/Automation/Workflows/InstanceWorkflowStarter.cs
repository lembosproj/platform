using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchR.Abstractions.Send;
using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

// ── Making them ──

/// <summary>
/// Makes workflows at instances, such as provision and release workflows, and retries them. It lets only one piece of
/// work run on an instance at a time (ADR012).
/// </summary>
internal sealed class InstanceWorkflowStarter(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    InstancePolicyCheck policy)
{
    /// <summary>
    /// Why work cannot start on the instance of <paramref name="group"/> now, because other work holds the instance.
    /// Null when it can.
    /// </summary>
    /// <param name="where">The instance as a person would name it, used in the refusal.</param>
    /// <remarks>
    /// Refused, not queued: the person asks again once the other work has finished. Two pieces of work on one instance
    /// would wait for each other's state lock anyway, and a plan must never make a real apply wait. Work that has not
    /// reached the instance yet does not refuse the person's work. A version's provision that waits for its turn, or a
    /// release's destination, waits for the person's work instead.
    /// </remarks>
    public ValueTask<string?> RefusalAtAsync(InstanceStepGroup group, string where, CancellationToken ct) =>
        RefusalAtAsync(group.RequireInstance().Id, where, ct);

    /// <summary>The same for any instance that a group would hold, such as the slot that a drain would hold.</summary>
    public ValueTask<string?> RefusalAtAsync(Guid instanceId, string where, CancellationToken ct) =>
        RefusalAtAsync(executions, instanceId, where, ct);

    /// <summary>
    /// The same, read through <paramref name="executions"/>. A page asks this before it offers the work.
    /// </summary>
    internal static async ValueTask<string?> RefusalAtAsync(
        IGroupExecutionReader executions, Guid instanceId, string where, CancellationToken ct) =>
        await executions.FindHolderAsync(instanceId, ct) is not null
            ? $"Other work is already running at {where}. Ask again when it has finished."
            : null;

    /// <summary>
    /// Makes <paramref name="question"/>, work that changes nothing: a preview's plans, or a drift check. Each group is
    /// reached at once, which takes its instance and starts its work on the worker. If other work holds any of its
    /// instances, the whole question is refused. No policy is asked, since nothing it does is judged.
    /// </summary>
    /// <param name="where">How each group's instance is named in a refusal.</param>
    public async ValueTask<TWorkflow> MakeQuestionAsync<TWorkflow>(
        TWorkflow question,
        Func<InstanceStepGroup, string> where,
        Guid? byId,
        CancellationToken ct)
        where TWorkflow : InstanceWorkflow
    {
        foreach (var group in question.InstanceStepGroups)
        {
            if (await RefusalAtAsync(group, where(group), ct) is { } refusal)
                throw new OrchestratorDomainException(refusal);
        }

        Add(question, question.LatestAttempt!, byId);
        return question;
    }

    /// <summary>
    /// Makes an apply laid out as <paramref name="workflow"/>. It is refused at once where a policy of its
    /// <see cref="InstanceWorkflow.GatePhase"/> blocks the work at any of its instances (ADR006). The person who asks
    /// learns it now, and nothing is recorded. Otherwise each instance step group is reached: it takes its instance and
    /// starts its plan on the worker, and its policy step asks the same policies again about its own plan.
    /// </summary>
    /// <remarks>
    /// The caller checks each instance first (<see cref="RefusalAtAsync(Guid, string, CancellationToken)"/>), so a busy instance is refused on its own.
    /// </remarks>
    /// <param name="imports">What its one instance step group imports into the tool's state before it plans.</param>
    public async ValueTask<TWorkflow> MakeApplyAsync<TWorkflow>(
        TWorkflow workflow, Guid byId, CancellationToken ct, IReadOnlyList<ResourceImport>? imports = null)
        where TWorkflow : InstanceWorkflow
    {
        await RefuseWhereBlockedAsync(workflow, ct);

        var made = Add(workflow, workflow.LatestAttempt!, byId);

        if (imports is { Count: > 0 })
            made.Single(execution => execution.GroupKey == workflow.InstanceStepGroups.Single().Key).Import(imports);

        WorkflowGraph.Advance(workflow, made, byId);
        return workflow;
    }

    /// <summary>
    /// Opens the next attempt of <paramref name="workflow"/> (ADR012), refused where policy now blocks it. A group that
    /// passed in the latest attempt is carried into the next as passed. Every other group runs again from its first
    /// step, so it plans, asks policy and waits for approval again, and takes its instance again.
    /// </summary>
    /// <param name="where">
    /// Names a group's instance as a person would, for the refusal when other work holds it.
    /// </param>
    /// <param name="adopt">
    /// Addresses the latest attempt found standing outside its tool's state, which the group that found each imports.
    /// </param>
    /// <param name="replace">Addresses imported as <paramref name="adopt"/>'s are, and then replaced.</param>
    /// <param name="emptied">
    /// The keys of the teardown groups whose state records no resources any more. They wait out no grace.
    /// </param>
    public async ValueTask<Attempt> RetryAsync(
        InstanceWorkflow workflow,
        Func<InstanceStepGroup, string> where,
        Guid byId,
        CancellationToken ct,
        IReadOnlyCollection<string>? adopt = null,
        IReadOnlyCollection<string>? replace = null,
        IReadOnlySet<string>? emptied = null)
    {
        var latest = workflow.LatestAttempt
            ?? throw new OrchestratorDomainException($"Workflow '{workflow.Id}' has no attempt to retry.");

        workflow.EnsureCanRetry();
        var ran = (await executions.ListForAttemptAsync(workflow.Id, latest.Sequence, ct))
            .ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal);

        bool Passed(StepGroup group) => CarriesOver(workflow, group, ran);

        foreach (var group in workflow.InstanceStepGroups.Where(group => !WaitsForItsTurn(workflow) && !Passed(group)))
        {
            if (await RefusalAtAsync(group, where(group), ct) is { } refusal)
                throw new OrchestratorDomainException(refusal);
        }

        if (await RetryBlockedAsync(policy, workflow, ct) is { } blocked)
            throw new OrchestratorDomainException(blocked);

        var imports = await AdoptionsAsync(workflow, ran, adopt ?? [], replace ?? [], ct);
        var attempt = workflow.Retry(byId);

        var made = workflow.Groups
            .Select(group => Passed(group)
                ? executions.Add(GroupExecution.CarriedOver(workflow, attempt, group, latest.Sequence, byId))
                : executions.Add(Fresh(
                    workflow, attempt, group, imports.GetValueOrDefault(group.Key), byId, emptied?.Contains(group.Key) == true)))
            .ToList();

        WorkflowGraph.Advance(workflow, made, byId);
        return attempt;
    }

    /// <summary>
    /// Whether a retry waits for what holds its instances rather than being refused: a queued provision, and a release
    /// along a path.
    /// </summary>
    internal static bool WaitsForItsTurn(InstanceWorkflow workflow) => workflow.IsQueued || workflow.WalksPath;

    /// <summary>
    /// Why policy refuses a retry of <paramref name="workflow"/> now; null where it does not. Work that waits for its
    /// turn is not refused here, since each level's policy step asks once the turn comes, and work that changes nothing
    /// is never judged.
    /// </summary>
    internal static async ValueTask<string?> RetryBlockedAsync(
        InstancePolicyCheck policy, InstanceWorkflow workflow, CancellationToken ct) =>
        workflow is DraftVersionPreviewWorkflow or DriftCheckWorkflow || WaitsForItsTurn(workflow)
            ? null
            : await BlockedAsync(policy, workflow, ct);

    /// <summary>Whether a retry carries <paramref name="group"/> over as passed, rather than running it again.</summary>
    /// <remarks>
    /// A destination is carried over only where everything after it passed too: a deploy group run again goes through its
    /// destination again — its policy, its queue, its placement.
    /// </remarks>
    /// <param name="ran">The latest attempt's group executions, by group key.</param>
    internal static bool CarriesOver(
        InstanceWorkflow workflow, StepGroup group, IReadOnlyDictionary<string, GroupExecution> ran) => group switch
        {
            InstanceStepGroup => ran.GetValueOrDefault(group.Key) is { HasPassed: true },
            DestinationStepGroup destination =>
                ran.GetValueOrDefault(group.Key) is { HasPassed: true }
                && workflow.GroupsAt(destination).All(behind => CarriesOver(workflow, behind, ran)),
            _ => false
        };

    private static GroupExecution Fresh(
        InstanceWorkflow workflow, Attempt attempt, StepGroup group, IReadOnlyList<ResourceImport>? imports, Guid byId,
        bool nothingStands)
    {
        var execution = new GroupExecution(workflow, attempt, group, byId, nothingStands);

        if (imports is { Count: > 0 })
            execution.Import(imports);

        return execution;
    }

    /// <summary>
    /// What each group of the next attempt imports: every address asked for, by the ID the latest attempt's failed row
    /// named for it, replaced where <paramref name="replace"/> asks. An address no failed row names is refused, since only
    /// what the tool itself found standing outside its state is adopted, never an ID typed in. So is one Lembos did not
    /// make (<see cref="Adoption"/>), since adopting it would put something else's resource under the instance.
    /// </summary>
    private async ValueTask<Dictionary<string, IReadOnlyList<ResourceImport>>> AdoptionsAsync(
        InstanceWorkflow workflow,
        IReadOnlyDictionary<string, GroupExecution> ran,
        IReadOnlyCollection<string> adopt,
        IReadOnlyCollection<string> replace,
        CancellationToken ct)
    {
        if (adopt.Count == 0 && replace.Count == 0)
            return [];

        if (adopt.Intersect(replace, StringComparer.Ordinal).FirstOrDefault() is { } both)
            throw new OrchestratorDomainException($"'{both}' is adopted or replaced, not both.");

        var standing = await ResourcesOutsideState.OfAsync(workflow, ran, executions, ct);
        var imports = new Dictionary<string, List<ResourceImport>>(StringComparer.Ordinal);

        foreach (var (address, replaces) in adopt.Distinct(StringComparer.Ordinal).Select(address => (address, false))
                     .Concat(replace.Distinct(StringComparer.Ordinal).Select(address => (address, true))))
        {
            var found = standing.FirstOrDefault(resource => resource.Address == address)
                ?? throw new OrchestratorDomainException(
                    $"'{address}' is not something the last attempt found standing outside its state, so there is nothing to adopt there.");

            if (found.WhyNot is { } notOurs)
                throw new OrchestratorDomainException(notOurs);

            if (!imports.TryGetValue(found.GroupKey, out var list))
                imports[found.GroupKey] = list = [];

            list.Add(new ResourceImport(address, found.ExistingId, replaces));
        }

        return imports.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<ResourceImport>)pair.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Refuses work that a policy of its <see cref="InstanceWorkflow.GatePhase"/> blocks at any of its instances. The
    /// policies are asked once for all the instances, before anything is planned (ADR006). Nothing is recorded, because
    /// each instance's policy step asks again.
    /// </summary>
    private async ValueTask RefuseWhereBlockedAsync(InstanceWorkflow workflow, CancellationToken ct)
    {
        if (await BlockedAsync(policy, workflow, ct) is { } blocked)
            throw new OrchestratorDomainException(blocked);
    }

    private static async ValueTask<string?> BlockedAsync(
        InstancePolicyCheck policy, InstanceWorkflow workflow, CancellationToken ct)
    {
        List<PolicyEvaluation> verdicts = [];

        foreach (var group in workflow.InstanceStepGroups)
        {
            verdicts.AddRange(await policy.EvaluateAtAsync(
                InstanceFacts.Of(workflow, group, resolved: null), workflow.GatePhase, ct));
        }

        var judged = new EvaluatePolicyReport([workflow.GatePhase], [.. verdicts.Distinct()]);

        return judged.Blocks ? judged.BlockedBecause : null;
    }

    private List<GroupExecution> Add(InstanceWorkflow workflow, Attempt attempt, Guid? byId)
    {
        workflows.Add(workflow);

        return [.. workflow.Groups.Select(group => executions.Add(new GroupExecution(workflow, attempt, group, byId)))];
    }
}

/// <summary>
/// What a step of a workflow at instances works from: its group execution, its workflow, and its group when the group
/// works on an instance. The gate has no group.
/// </summary>
internal sealed record InstanceStepContext(GroupExecution Execution, InstanceWorkflow Workflow, InstanceStepGroup? Group)
{
    public static async ValueTask<InstanceStepContext> LoadAsync(
        WorkflowStepRef step,
        IGroupExecutionRepository executions,
        IWorkflowReader workflows,
        CancellationToken ct)
    {
        var (execution, workflow) = await WorkflowStepContext.LoadAsync(step, executions, workflows, ct);

        return workflow is InstanceWorkflow atInstances
            ? new InstanceStepContext(execution, atInstances, atInstances.InstanceStepGroupOf(execution.GroupKey))
            : throw new OrchestratorDomainException($"Step '{step.StepKey}' is not a step of a workflow at instances.");
    }

    public InstanceStepGroup RequireGroup() =>
        Group ?? throw new OrchestratorDomainException($"Group '{Execution.GroupKey}' works on no instance.");

    /// <summary>The facts about the group's work, with what its first step resolved, once it has.</summary>
    public InstanceFacts Facts => InstanceFacts.Of(Workflow, RequireGroup(), ResolvedConfiguration(Execution));

    /// <summary>The instance as a person would name it.</summary>
    public string Where => $"slot '{RequireGroup().SlotName}'";

    /// <summary>The configuration the group's first step worked out; null until that step has finished.</summary>
    public static ResolveConfigurationReport? ResolvedConfiguration(GroupExecution execution) =>
        execution.FindStep(InstanceWorkflow.Keys.Resolve)?.Report as ResolveConfigurationReport;
}

/// <summary>
/// Whether a component's build may still ship. It is asked again as its group starts and before it applies.
/// </summary>
/// <remarks>
/// Quarantine exists to stop a build from shipping, and a group waiting for approval can be days older than the
/// disclosure that withdrew its image. So it is asked again on the server, never trusted from the request.
/// </remarks>
internal static class InstanceBuildCheck
{
    /// <summary>Why the group's build may not ship now; null for a group with no build, or one that may.</summary>
    public static async ValueTask<string?> RefusalAsync(
        InstanceStepGroup group, IArtifactReader artifacts, CancellationToken ct)
    {
        if (group is not ReleaseStepGroup { ArtifactRef: { } artifactRef })
            return null;

        var artifact = await artifacts.GetAsync(artifactRef.Id, ct);

        return artifact switch
        {
            null => $"Artifact '{artifactRef.Id}' no longer exists, so there is nothing to deploy.",
            { IsDeployable: false } => $"Artifact '{artifact.Coordinate}' is {artifact.Status} and cannot be deployed."
                                       + (artifact.QuarantineReason is { } reason ? $" {reason}" : string.Empty),
            _ => null
        };
    }
}

// ── An instance step group's steps ──

/// <summary>
/// Works out an instance step group's configuration when the group starts, and completes the group's first step with
/// it: the target the tool runs against, and the tool's state and providers or its release (ADR012). It also checks
/// that the state would not move away from what is deployed there.
/// </summary>
/// <remarks>
/// <b>A refusal fails the step, with the reason</b>: a target that is gone or does not accept work, a provider key that
/// no target answers, state that would move. The worker reads the failed step and stops. The command itself does not
/// fail, so it is not sent again and again.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record ResolveInstanceConfigurationCommand(Guid GroupExecutionId, string StepKey)
    : ICommand<ResolveInstanceConfigurationCommand>;

internal sealed class ResolveInstanceConfigurationCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IEnvironmentReader environments,
    IEnvironmentInstanceReader environmentInstances,
    IWorkloadInstanceReader workloadInstances,
    IComponentReader components,
    IResourceReader resources,
    IBlueprintReader blueprints,
    IExecutionTargetReader targets,
    IArtifactReader artifacts,
    InstanceInputResolver inputs,
    ICurrentPrincipal principal) : IRequestHandler<ResolveInstanceConfigurationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ResolveInstanceConfigurationCommand request, CancellationToken cancellationToken)
    {
        var (execution, workflow, group) = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);

        if (execution.FindStep(request.StepKey) is { IsEnded: true })
            return execution.Id;

        ResolveConfigurationReport resolved;

        try
        {
            var at = group ?? throw new OrchestratorDomainException($"Group '{execution.GroupKey}' works on no instance.");

            if (await InstanceBuildCheck.RefusalAsync(at, artifacts, cancellationToken) is { } refused)
                throw new OrchestratorDomainException(refused);

            resolved = await ResolveAsync(workflow, at, cancellationToken);

            resolved = at is DriftCheckStepGroup
                ? resolved with { Inputs = await AppliedInputsAsync(workflow, at, resolved, cancellationToken) }
                : resolved with { Inputs = await WorkedOutInputsAsync(workflow, at, resolved, cancellationToken) };
        }
        catch (Exception refused) when (refused is OrchestratorDomainException or NotFoundException)
        {
            execution.FailStep(request.StepKey, refused.Message, principal.PrincipalId);
            return execution.Id;
        }

        execution.CompleteStep(request.StepKey, resolved, principal.PrincipalId);
        return execution.Id;
    }

    /// <summary>
    /// The inputs, worked out once, so both halves call the module with the same values and the deployment it makes
    /// records what it was applied with.
    /// </summary>
    private async ValueTask<ResolvedInputs> WorkedOutInputsAsync(
        InstanceWorkflow workflow, InstanceStepGroup group, ResolveConfigurationReport resolved, CancellationToken ct)
    {
        var worked = await inputs.ForAsync(InstanceFacts.Of(workflow, group, resolved), ct);
        return new ResolvedInputs(worked.ValuesJson, worked.OutputNames, worked.Unresolved);
    }

    /// <summary>
    /// For a drift check, the values the standing deployment was applied with. The check asks the tool about the module
    /// as it was applied, so a value that changed since is never read as drift. The values are worked out as for a
    /// deploy only where the deployment was made before inputs were kept.
    /// </summary>
    private async ValueTask<ResolvedInputs> AppliedInputsAsync(
        InstanceWorkflow workflow, InstanceStepGroup group, ResolveConfigurationReport resolved, CancellationToken ct)
    {
        if ((await StandingAsync(group, ct))?.InputsJson is not { } applied)
            return await WorkedOutInputsAsync(workflow, group, resolved, ct);

        // The outputs the root re-exports come from the blueprint version, and working them out can fail where a
        // dependency is gone since; the check reads resources, not outputs, so it goes on without them.
        try
        {
            return new ResolvedInputs(applied, (await WorkedOutInputsAsync(workflow, group, resolved, ct)).OutputNames, []);
        }
        catch (Exception refused) when (refused is OrchestratorDomainException or NotFoundException)
        {
            return new ResolvedInputs(applied, [], []);
        }
    }

    /// <summary>The deployment that stands at the group's instance; null where nothing was ever built there.</summary>
    private async ValueTask<Deployment?> StandingAsync(InstanceStepGroup group, CancellationToken ct)
    {
        Instance? instance = group.Level switch
        {
            InstanceType.Slot => await environmentInstances.GetAsync(group.RequireInstance().Id, ct),
            InstanceType.Foundation => await environmentInstances.GetFoundationAsync(group.EnvironmentRef.Id, ct),
            _ => await workloadInstances.GetAsync(group.RequireInstance().Id, ct)
        };

        return instance?.Deployment;
    }

    private async ValueTask<ResolveConfigurationReport> ResolveAsync(
        InstanceWorkflow workflow, InstanceStepGroup group, CancellationToken ct)
    {
        // A teardown destroys what stands, and a drift check reads it, so each works against what that was built with:
        // the target and the state it was deployed with, never ones worked out again. Where nothing was ever built, a
        // teardown is worked out as for a build, and a drift check has nothing to read.
        if (group is TeardownStepGroup or DriftCheckStepGroup)
        {
            if (await StandingAsync(group, ct) is { } standing)
                return new ResolveConfigurationReport(standing.ExecutionTargetRef, standing.ToolContext);

            if (group is DriftCheckStepGroup)
                throw new OrchestratorDomainException($"Nothing stands in slot '{group.SlotName}' to check for drift.");
        }

        var environment = await environments.GetAsync(group.EnvironmentRef.Id, ct)
            ?? throw new NotFoundException("Environment", group.EnvironmentRef.Id);

        var version = group.EnvironmentVersionRef is { } pinned
            ? environment.FindVersion(pinned.Id)
              ?? throw new NotFoundException("EnvironmentVersion", pinned.Id)
            : null;

        var slot = await environmentInstances.GetForSlotAsync(environment.Id, group.SlotName, ct)
            ?? throw new OrchestratorDomainException(
                $"'{environment.Name}/{group.SlotName}' has never been built, so there is nothing to work against.");

        var blueprintVersion = await blueprints.GetVersionByIdAsync(group.BlueprintVersionRef.Id, ct)
            ?? throw new NotFoundException("BlueprintVersion", group.BlueprintVersionRef.Id);

        var work = InstanceFacts.Of(workflow, group, resolved: null);
        var level = BlueprintToolResolver.ToolOf(blueprintVersion, slotLevel: group.Level == InstanceType.Slot);

        var reach = await InstanceTargetResolver.ResolveAsync(
            environment, version, group.SlotName, slot, level, targets, blueprints, ct);

        var name = work.InstanceType switch
        {
            InstanceType.Component => (await components.GetAsync(work.SubjectRef.Id, ct))?.Name.Name,
            InstanceType.Resource => (await resources.GetAsync(work.SubjectRef.Id, ct))?.Name.Name,
            _ => null
        };

        await InstanceTargetResolver.EnsureStateStaysAsync(
            workloadInstances, environmentInstances, work.InstanceType, work.SubjectRef, environment.Id, group.SlotName,
            group.Tool, reach, name ?? $"'{environment.Name}/{group.SlotName}'", ct);

        return new ResolveConfigurationReport(
            reach.TargetRef,
            reach.ContextFor(work.InstanceType, work.SubjectRef, environment, group.SlotName, name));
    }
}

/// <summary>
/// Completes a step whose type only reports that it finished, such as preparing the workspace, and stores what it
/// printed as its transcript.
/// </summary>
/// <param name="Output">
/// What the step printed. It is used as the transcript only if no output reached the store while the step ran (ADR013).
/// </param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record CompleteWorkflowStepCommand(Guid GroupExecutionId, string StepKey, string? Output = null)
    : ICommand<CompleteWorkflowStepCommand>;

internal sealed class CompleteWorkflowStepCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<CompleteWorkflowStepCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CompleteWorkflowStepCommand request, CancellationToken cancellationToken)
    {
        var (execution, _) = await WorkflowStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);

        var step = execution.FindStep(request.StepKey)!;

        if (step.Status == StepStatus.Succeeded)
            return execution.Id;

        var report = StepReport.EmptyFor(step.Type)
            ?? throw new OrchestratorDomainException(
                $"Step '{request.StepKey}' is {Article.Before(step.Type)} step, which has a report with content. Use the command that records that report.");

        await transcripts.SealAsync(execution, step, request.Output, principal.PrincipalId, cancellationToken);

        execution.CompleteStep(request.StepKey, report, principal.PrincipalId);
        return execution.Id;
    }
}

/// <summary>
/// Records what a plan found: whether applying it would change anything, how many resources it would add, change and
/// destroy where the tool counted them, and the fingerprint of every change it holds.
/// </summary>
/// <param name="Fingerprint">
/// A digest of each resource address with its actions. The apply plans again and goes on only when its plan has the
/// same fingerprint.
/// </param>
/// <param name="Output">What the step printed; see <see cref="CompleteWorkflowStepCommand.Output"/>.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record RecordPlanCommand(
    Guid GroupExecutionId,
    string StepKey,
    bool HasChanges,
    int? Add = null,
    int? Change = null,
    int? Destroy = null,
    string? Fingerprint = null,
    string? Output = null,
    IReadOnlyList<PlannedChangeInput>? Changes = null,
    int Omitted = 0) : ICommand<RecordPlanCommand>;

/// <summary>One thing on which a plan or a diff would take an action.</summary>
/// <param name="Kubernetes">For a Kubernetes object, what names it.</param>
public sealed record PlannedChangeInput(string Address, [property: AcceptedValues(typeof(ChangeAction))] string Action, KubernetesObjectInput? Kubernetes = null);

/// <summary>What names a Kubernetes object: its API version, kind, namespace and name.</summary>
public sealed record KubernetesObjectInput(string? ApiVersion, string Kind, string? Namespace, string Name);

internal sealed class RecordPlanCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<RecordPlanCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordPlanCommand request, CancellationToken cancellationToken)
    {
        var (execution, _, _) = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);

        var step = execution.FindStep(request.StepKey)!;
        var report = new PlanReport(
            request.HasChanges, request.Add, request.Change, request.Destroy, request.Fingerprint,
            PlannedChangeMapping.ToChanges(request.Changes), request.Omitted);

        if (step.Status == StepStatus.Succeeded && step.Report == report)
            return execution.Id;

        await transcripts.SealAsync(execution, step, request.Output, principal.PrincipalId, cancellationToken);

        execution.CompleteStep(request.StepKey, report, principal.PrincipalId);
        return execution.Id;
    }
}

/// <summary>
/// Records what comparing a chart's rendered manifest with what is installed found: whether installing would change
/// anything, how many objects, and the fingerprint of the difference.
/// </summary>
/// <param name="Fingerprint">
/// A digest of the difference. The upgrade compares again and goes on only when it matches.
/// </param>
/// <param name="Output">What the step printed; see <see cref="CompleteWorkflowStepCommand.Output"/>.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record RecordDiffCommand(
    Guid GroupExecutionId,
    string StepKey,
    bool HasChanges,
    int? ObjectsChanged = null,
    string? Fingerprint = null,
    string? Output = null,
    IReadOnlyList<PlannedChangeInput>? Changes = null,
    int Omitted = 0) : ICommand<RecordDiffCommand>;

internal sealed class RecordDiffCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<RecordDiffCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordDiffCommand request, CancellationToken cancellationToken)
    {
        var (execution, _, _) = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);

        var step = execution.FindStep(request.StepKey)!;
        var report = new DiffReport(
            request.HasChanges, request.ObjectsChanged, request.Fingerprint, PlannedChangeMapping.ToChanges(request.Changes),
            request.Omitted);

        if (step.Status == StepStatus.Succeeded && step.Report == report)
            return execution.Id;

        await transcripts.SealAsync(execution, step, request.Output, principal.PrincipalId, cancellationToken);

        execution.CompleteStep(request.StepKey, report, principal.PrincipalId);
        return execution.Id;
    }
}

/// <summary>
/// Records what the step that changes an instance did to each thing its plan or difference named: an apply's or a
/// destroy's resources, as the tool reported them one by one, or an upgrade's or an uninstall's objects. With an error,
/// the step failed, and the report says how far it got: what was done, what failed, and what was not reached.
/// </summary>
/// <param name="Changes">
/// Each resource the plan named, with how its change ended; null where the tool could not say.
/// </param>
/// <param name="Omitted">How many more things the plan took an action on than <paramref name="Changes"/> names.</param>
/// <param name="Error">Why the step failed; null for a step that went through.</param>
/// <param name="Output">What the step printed; see <see cref="CompleteWorkflowStepCommand.Output"/>.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record RecordApplyCommand(
    Guid GroupExecutionId,
    string StepKey,
    IReadOnlyList<AppliedChangeInput>? Changes = null,
    int Omitted = 0,
    string? Error = null,
    string? Output = null) : ICommand<RecordApplyCommand>;

/// <summary>What the step that changes an instance did to one resource or object.</summary>
/// <param name="Seconds">How long the tool took over it, where it said.</param>
/// <param name="Kubernetes">For a Kubernetes object, what names it.</param>
/// <param name="Error">What went wrong with it, where the tool tied an error to it.</param>
/// <param name="ExistingId">
/// The ID of what already stands at its address outside the state, where the tool's error named one.
/// </param>
public sealed record AppliedChangeInput(
    string Address,
    [property: AcceptedValues(typeof(ChangeAction))] string Action,
    [property: AcceptedValues(typeof(ChangeOutcome))] string Outcome,
    int? Seconds = null,
    KubernetesObjectInput? Kubernetes = null,
    string? Error = null,
    string? ExistingId = null);

internal sealed class RecordApplyCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<RecordApplyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordApplyCommand request, CancellationToken cancellationToken)
    {
        var (execution, _, _) = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);

        var step = execution.FindStep(request.StepKey)!;
        var changes = PlannedChangeMapping.ToApplied(request.Changes);
        StepReport report = step.Type switch
        {
            WorkflowStepType.Apply => new ApplyReport(changes, request.Omitted),
            WorkflowStepType.Destroy => new DestroyReport(changes, request.Omitted),
            WorkflowStepType.Upgrade => new UpgradeReport(changes, request.Omitted),
            WorkflowStepType.Uninstall => new UninstallReport(changes, request.Omitted),
            var other => throw new OrchestratorDomainException(
                $"Step '{request.StepKey}' is {Article.Before(other)} step; only the step that changes an instance reports what it did "
                + "to each resource.")
        };

        // The same report delivered twice is recognised by the state it left, not by a token (ADR007).
        if (step.Status == (request.Error is null ? StepStatus.Succeeded : StepStatus.Failed) && step.Report == report)
            return execution.Id;

        await transcripts.SealAsync(execution, step, request.Output, principal.PrincipalId, cancellationToken);

        if (request.Error is { } error)
            execution.FailStep(request.StepKey, error, principal.PrincipalId, report);
        else
            execution.CompleteStep(request.StepKey, report, principal.PrincipalId);

        return execution.Id;
    }
}

/// <summary>
/// Evaluates the policies that apply at an instance step group's policy step against the group's plan. These are the
/// on-plan policies, and the before-deploy or before-teardown ones. It records each verdict on the step, and waits there
/// for the people the verdicts ask to agree (ADR006).
/// </summary>
/// <remarks>
/// <para>
/// <b>Evaluated here, never taken from the caller</b>, from the same facts an apply is evaluated with. A preview's
/// verdicts are the ones an apply would get. They never fail it or hold it, because a preview only asks.
/// </para>
/// <para>
/// <b>For an apply</b>, a verdict that blocks fails the step with the verdicts. A plan that found no changes passes it
/// and skips the change: there is nothing to agree to. Otherwise the step waits for the people the verdicts ask for,
/// and passes at once where they ask for nobody.
/// </para>
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record EvaluateInstancePolicyCommand(Guid GroupExecutionId, string StepKey)
    : ICommand<EvaluateInstancePolicyCommand>;

internal sealed class EvaluateInstancePolicyCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    InstancePolicyCheck policy,
    ApproverCheck approvers,
    ICurrentPrincipal principal) : IRequestHandler<EvaluateInstancePolicyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(EvaluateInstancePolicyCommand request, CancellationToken cancellationToken)
    {
        var step = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);
        var (execution, workflow, _) = step;
        var by = principal.PrincipalId;

        // Asked already: a step that waits for approvals keeps who has agreed when the activity is delivered again.
        if (execution.FindStep(request.StepKey) is { IsEnded: true }
            or { Status: StepStatus.Waiting, Report: EvaluatePolicyReport { Approvals: not null } })
        {
            return execution.Id;
        }

        var checkpoints = workflow.PolicyCheckpointsOf(execution.GroupKey, request.StepKey);

        if (checkpoints.Count == 0)
            throw new OrchestratorDomainException($"Step '{request.StepKey}' is not a policy step.");

        var group = step.RequireGroup();
        List<PolicyEvaluation> verdicts = [];

        foreach (var checkpoint in checkpoints)
            verdicts.AddRange(await policy.EvaluateAtAsync(step.Facts, checkpoint, cancellationToken));

        var report = new EvaluatePolicyReport(checkpoints, verdicts);

        if (group is PreviewStepGroup)
        {
            execution.CompletePolicyStep(request.StepKey, report, by);
            return execution.Id;
        }

        if (report.Blocks)
        {
            execution.FailStep(request.StepKey, report.BlockedBecause, by, report);
            return execution.Id;
        }

        // Nothing to change, so nothing to agree to and nothing to apply. What the instance published is still read.
        if (execution.FindStep(group.PlanningStep)?.Report is PlanReport { HasChanges: false }
            or DiffReport { HasChanges: false })
        {
            execution.CompletePolicyStep(request.StepKey, report, by);
            execution.SkipStep(group.ChangingStep, "No changes.", by);
            return execution.Id;
        }

        execution.AskApprovals(
            request.StepKey,
            report,
            by,
            await approvers.ShortfallAsync(
                workflow, group, report.Asks, workflow.FindAttempt(execution.Attempt)?.CreatedById, cancellationToken));

        return execution.Id;
    }
}

/// <summary>
/// Starts the step that changes an instance — the apply, or the upgrade — once the plan the worker made again is the
/// plan that was approved. If it differs, the step fails and says so, and nothing is changed.
/// </summary>
/// <remarks>
/// The group held its instance from the plan to here, so no other work in Lembos worked on it. A plan that differs
/// means something changed outside Lembos, or in what the instance reads, and that was not approved. The one exception
/// is this step's own earlier try: interrupted after it made part of the approved changes, it leaves a plan that
/// differs. A plan that then does only less of what was approved is applied under the same approval
/// (<see cref="PlannedChange.OnlyLessOf"/>), and any other says so rather than blame something outside Lembos.
/// </remarks>
/// <param name="PlannedChanges">
/// The fingerprint of the plan the worker made again, worked out as the plan step's was.
/// </param>
/// <param name="Changes">What the plan made again would act on, as the plan step lists its changes.</param>
/// <param name="Omitted">How many more it would act on than <paramref name="Changes"/> names.</param>
/// <returns>Whether the worker may change the instance.</returns>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record StartApplyCommand(
    Guid GroupExecutionId,
    string StepKey,
    string PlannedChanges,
    IReadOnlyList<PlannedChangeInput>? Changes = null,
    int Omitted = 0) : ICommand<StartApplyCommand, bool>;

/// <remarks>
/// A step it fails keeps what it printed: an interrupted try's output, which says how far that try got, is sealed
/// with it, as any failed step's is.
/// </remarks>
internal sealed class StartApplyCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IArtifactReader artifacts,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<StartApplyCommand, ValueTask<bool>>
{
    public async ValueTask<bool> Handle(StartApplyCommand request, CancellationToken cancellationToken)
    {
        var step = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);
        var execution = step.Execution;
        var group = step.RequireGroup();

        if (request.StepKey != group.ChangingStep)
            throw new OrchestratorDomainException($"Step '{request.StepKey}' does not change the instance.");

        var changing = execution.FindStep(request.StepKey)!;

        switch (changing.Status)
        {
            case StepStatus.Running:
                return true;
            case not StepStatus.Pending:
                return false;
        }

        if (await InstanceBuildCheck.RefusalAsync(group, artifacts, cancellationToken) is { } withdrawn)
        {
            await transcripts.SealAsync(execution, changing, null, principal.PrincipalId, cancellationToken);
            execution.FailStep(request.StepKey, $"{withdrawn} Nothing was applied in {step.Where}.", principal.PrincipalId);
            return false;
        }

        var planned = execution.FindStep(group.PlanningStep)?.Report;
        var approved = planned?.PlannedChanges;
        var (approvedChanges, approvedOmitted) = planned switch
        {
            PlanReport plan => (plan.Changes, plan.Omitted),
            DiffReport diff => (diff.Changes, diff.Omitted),
            _ => (null, 0)
        };

        // A step interrupted while it worked goes back to pending, but keeps when it first started.
        var beyond = changing.StartedAt is null
            ? null
            : PlannedChange.BeyondApproved(
                approvedChanges, approvedOmitted, PlannedChangeMapping.ToChanges(request.Changes), request.Omitted);

        if (approved is null
            || (!string.Equals(approved, request.PlannedChanges, StringComparison.Ordinal)
                && (changing.StartedAt is null || beyond is not null)))
        {
            await transcripts.SealAsync(execution, changing, null, principal.PrincipalId, cancellationToken);
            execution.FailStep(
                request.StepKey,
                changing.StartedAt is null
                    ? $"The plan changed since it was approved, so nothing was applied in {step.Where}. Something "
                      + "changed there outside Lembos, or in what it reads. Ask for a new apply to plan and approve it "
                      + "again."
                    : $"The plan changed since it was approved, so nothing more was applied in {step.Where}. An "
                      + "earlier try of this step was interrupted when its worker went away, and it had made part of "
                      + $"the approved changes, but the plan now holds {beyond ?? "changes it cannot compare"}. Ask for it again, to plan what is left "
                      + "and approve that.",
                principal.PrincipalId);

            return false;
        }

        execution.StartStep(request.StepKey, principal.PrincipalId);
        return true;
    }
}

/// <summary>
/// Records what an instance published once it was applied, and what now stands there: the instance records the
/// deployment, and what is there is what was asked for (ADR005). One of an environment's levels also gives its slots
/// the values it published and the targets it generates (ADR011).
/// </summary>
/// <param name="Outputs">
/// What a module published, as one JSON object. A chart publishes nothing of its own. Its outputs are read from the
/// sources its blueprint level declares, and the worker sends only what it read from the cluster for its extract
/// outputs.
/// </param>
/// <param name="SensitiveOutputNames">Which of the outputs the tool marked sensitive.</param>
/// <param name="Output">What the step printed; see <see cref="CompleteWorkflowStepCommand.Output"/>.</param>
/// <param name="Standing">
/// What the tool recorded standing once the work ended — each resource of a module's state, each object of a chart's
/// release — with what it holds; none where it could not be read. At most <see cref="PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="StandingOmitted">How many more stand than <paramref name="Standing"/> names.</param>
/// <param name="OutputTypes">Each output's type as the tool reported it beside the value; none for a chart.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record RecordOutputsCommand(
    Guid GroupExecutionId,
    string StepKey,
    string? Outputs = null,
    IReadOnlyList<string>? SensitiveOutputNames = null,
    string? Output = null,
    IReadOnlyList<StandingResourceInput>? Standing = null,
    int StandingOmitted = 0,
    IReadOnlyList<OutputTypeInput>? OutputTypes = null) : ICommand<RecordOutputsCommand>;

/// <summary>One output's type as its tool reported it.</summary>
/// <param name="TypeSchema">The type as JSON Schema: <c>{"type":"string"}</c>.</param>
public sealed record OutputTypeInput(string Name, string TypeSchema);

/// <summary>One resource or object a deployment left standing, as its tool recorded it.</summary>
/// <param name="Values">
/// What it holds, as one JSON object; left out where it is longer than <see cref="PlannedChangeList.MaxValues"/>.
/// </param>
/// <param name="Sensitive">
/// The attributes the tool marks sensitive, or a Secret's value paths, whose values are not in
/// <paramref name="Values"/>.
/// </param>
/// <param name="Kubernetes">For an object a chart's release installed, what names it.</param>
public sealed record StandingResourceInput(
    string Address, string? Values = null, IReadOnlyList<string>? Sensitive = null, KubernetesObjectInput? Kubernetes = null);

internal sealed class RecordOutputsCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IWorkloadInstanceRepository workloadInstances,
    IEnvironmentInstanceRepository environmentInstances,
    IEnvironmentRepository environments,
    IBlueprintReader blueprints,
    IExecutionTargetRepository targets,
    InstanceInputResolver inputs,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<RecordOutputsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordOutputsCommand request, CancellationToken cancellationToken)
    {
        var step = await InstanceStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);
        var execution = step.Execution;
        var group = step.RequireGroup();
        var found = execution.FindStep(request.StepKey)!;

        if (found.Status == StepStatus.Succeeded)
            return execution.Id;

        if (group is PreviewStepGroup)
            throw new OrchestratorDomainException("A preview changes nothing, and publishes nothing.");

        var resolved = InstanceStepContext.ResolvedConfiguration(execution)
            ?? throw new OrchestratorDomainException($"Group '{execution.GroupKey}' has not worked out its configuration.");

        var work = step.Facts;
        // A chart publishes nothing of its own: its outputs are the level's mappings, with what the status step read
        // from the cluster for its extract outputs.
        var outputs = found.Type == WorkflowStepType.ReadStatus
            ? (await inputs.OutputsAsync(work, cancellationToken, extracted: request.Outputs))?.Json
            : request.Outputs;
        IReadOnlyList<string> sensitive = [.. (request.SensitiveOutputNames ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        IReadOnlyList<string> names = OutputNamesOf(outputs);

        IReadOnlyList<StandingResource>? standing = request.Standing is null
            ? null
            :
            [
                .. request.Standing
                    .Select(resource => new StandingResource(
                        resource.Address,
                        resource.Values,
                        resource.Sensitive is { Count: > 0 } marked
                            ? [.. marked.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
                            : null,
                        resource.Kubernetes is { } named
                            ? new KubernetesObject(named.ApiVersion, named.Kind, named.Namespace, named.Name)
                            : null))
                    .OrderBy(resource => resource.Address, StringComparer.Ordinal)
            ];

        StepReport report = found.Type == WorkflowStepType.ReadStatus
            ? new ReadStatusReport(names, sensitive, standing, request.StandingOmitted)
            : new ReadOutputsReport(names, sensitive, standing, request.StandingOmitted);

        await transcripts.SealAsync(execution, found, request.Output, principal.PrincipalId, cancellationToken);
        execution.CompleteStep(request.StepKey, report, principal.PrincipalId);

        var deployment = new Deployment(
            EntityRef.To(AutomationEntityTypes.GroupExecution, execution.Id),
            DateTimeOffset.UtcNow,
            group.BlueprintVersionRef,
            group.Tool,
            resolved.ToolContext,
            resolved.ExecutionTargetRef,
            work.ArtifactRef,
            group.SpecVersionRef,
            group.EnvironmentVersionRef,
            outputs,
            sensitive,
            InputsJson: resolved.Inputs?.ValuesJson,
            OutputTypes: TypesOf(request.OutputTypes, names));

        await InstanceDeploymentRecorder.RecordDeploymentAsync(
            work, deployment, workloadInstances, environmentInstances, principal.PrincipalId, cancellationToken);

        if (group is { Level: InstanceType.Foundation or InstanceType.Slot, EnvironmentVersionRef: { } versionRef })
        {
            await EnvironmentLevelRecorder.RecordBuiltAsync(
                group.Level == InstanceType.Foundation ? EnvironmentLevel.Foundation : EnvironmentLevel.Slot,
                group.EnvironmentRef, group.SlotName, versionRef, outputs, sensitive, environments, environmentInstances,
                blueprints, targets, principal.PrincipalId, cancellationToken);
        }

        return execution.Id;
    }

    /// <summary>
    /// The reported types of the outputs the work published, each a JSON object. A type for an output it did not
    /// publish, or a type that is not a schema, is not kept.
    /// </summary>
    private static IReadOnlyDictionary<string, string>? TypesOf(IReadOnlyList<OutputTypeInput>? types, IReadOnlyList<string> published)
    {
        if (types is null or { Count: 0 })
            return null;

        var kept = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var type in types.Where(type => published.Contains(type.Name, StringComparer.Ordinal)))
        {
            try
            {
                if (JsonNode.Parse(type.TypeSchema) is JsonObject schema)
                    kept[type.Name] = schema.ToJsonString();
            }
            catch (JsonException)
            {
                // Not a schema: the output is shown with the version's type, or none.
            }
        }

        return kept.Count == 0 ? null : kept;
    }

    private static List<string> OutputNamesOf(string? outputs)
    {
        if (string.IsNullOrWhiteSpace(outputs))
            return [];

        using var document = JsonDocument.Parse(outputs);

        return document.RootElement.ValueKind == JsonValueKind.Object
            ? [.. document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)]
            : [];
    }
}

// ── What the worker reads ──

/// <summary>
/// The input values an instance step group's module is called with, worked out by the Orchestrator once, by the group's
/// first step (see <see cref="InstanceInputsModel"/>). Available once that step has finished.
/// </summary>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record GetInstanceInputsQuery(Guid GroupExecutionId) : IQuery<GetInstanceInputsQuery, InstanceInputsModel>;

internal sealed class GetInstanceInputsQueryHandler(
    IGroupExecutionReader executions,
    IWorkflowReader workflows,
    InstanceInputResolver inputs) : IRequestHandler<GetInstanceInputsQuery, ValueTask<InstanceInputsModel>>
{
    public async ValueTask<InstanceInputsModel> Handle(GetInstanceInputsQuery request, CancellationToken cancellationToken)
    {
        var execution = await executions.GetAsync(request.GroupExecutionId, cancellationToken)
            ?? throw new NotFoundException("GroupExecution", request.GroupExecutionId);

        if (await workflows.GetAsync(execution.WorkflowId, cancellationToken) is not InstanceWorkflow workflow
            || workflow.InstanceStepGroupOf(execution.GroupKey) is not { } group)
        {
            throw new OrchestratorDomainException($"Group execution '{execution.Id}' works on no instance.");
        }

        var resolved = InstanceStepContext.ResolvedConfiguration(execution)
            ?? throw new OrchestratorDomainException(
                $"Group execution '{execution.Id}' has not worked out its configuration yet, so it has no input values.");

        // What the first step worked out, so a later half calls the module with the values the first planned with.
        // Worked out here only for a group that started before they were kept. The objects its extract outputs read are
        // worked out each time: their names read only what the group fixed already, its release among them.
        var facts = InstanceFacts.Of(workflow, group, resolved);
        var fresh = await inputs.ForAsync(facts, cancellationToken);

        return resolved.Inputs is { } kept
            ? new InstanceInputsModel(kept.ValuesJson, kept.OutputNames, kept.Unresolved, fresh.Extractions)
            : fresh;
    }
}

/// <summary>A plan's or a diff's changes as the Worker sends them, read into the report.</summary>
internal static class PlannedChangeMapping
{
    public static IReadOnlyList<PlannedChange>? ToChanges(IReadOnlyList<PlannedChangeInput>? changes) =>
        changes is null
            ? null
            :
            [
                .. changes.Select(change => new PlannedChange(
                    change.Address, RequestMapping.ToEnum<ChangeAction>(change.Action, "changes.action"), ToObject(change.Kubernetes)))
            ];

    public static IReadOnlyList<AppliedChange>? ToApplied(IReadOnlyList<AppliedChangeInput>? changes) =>
        changes is null
            ? null
            :
            [
                .. changes.Select(change => new AppliedChange(
                    change.Address,
                    RequestMapping.ToEnum<ChangeAction>(change.Action, "changes.action"),
                    RequestMapping.ToEnum<ChangeOutcome>(change.Outcome, "changes.outcome"),
                    change.Seconds,
                    ToObject(change.Kubernetes),
                    change.Error,
                    string.IsNullOrWhiteSpace(change.ExistingId) ? null : change.ExistingId))
            ];

    private static KubernetesObject? ToObject(KubernetesObjectInput? named) =>
        named is null ? null : new KubernetesObject(named.ApiVersion, named.Kind, named.Namespace, named.Name);
}
