using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>
/// Passes the gates of running releases along a path, where they may pass (ADR015). With a subject, these are the
/// releases of one component or resource, and the releases whose gates wait for it to be built. Where
/// <see cref="SubjectId"/> is null, these are the releases of every subject.
/// </summary>
/// <remarks>
/// <para>
/// <b>Entering an environment</b> first asks promotion-time policy, and then waits for the people the policy asks for.
/// Then it waits while the environment is frozen, while the subject's releases are suspended there, while a provision
/// builds the slots it deploys to, while other work holds a placement it would deploy to or take away, while something
/// whose outputs its version reads is not built there, while a slot it deploys to is not built and nothing builds it,
/// or while the destination's queue puts another release first. These fail it instead: a component's build that was
/// quarantined after the release was made, and a dependency where nobody can tell which instance to read. When
/// nothing holds it, one save does all of the following. Each slot is placed: made, or brought up to the version with
/// the spec's values resolved, and a component's placement is moved to the release's build. Each deploy group is bound
/// to its placement. A slot that no longer takes rollouts is passed over. The placements the version no longer names
/// are marked as being taken away. Pre-deploy policy is asked about what the release deploys, and decommission policy
/// about what it takes away. The first deploy groups are reached.
/// </para>
/// <para>
/// <b>An environment the version leaves</b> is not on the path. Its entry gate waits while a freeze, a suspension or
/// other work at the placements it takes away holds it. Then it marks those placements as being taken away, and asks
/// decommission policy.
/// </para>
/// <para>
/// <b>An exit gate</b> passes as soon as it is reached, and records what the release did in its environment. The
/// environments after it are reached in the same save.
/// </para>
/// <para>
/// <b>The queue</b> is read from the other releases of the same subject at the same destination. With newest-wins, a
/// release supersedes the older ones waiting there. A newer release that has been there, is going there or waits there
/// supersedes it. With in-order, a release waits for the older ones. With alongside, a release skips the queue. A
/// verdict that blocks fails its step, and Retry asks again. When nothing has changed, the command changes nothing.
/// </para>
/// </remarks>
/// <param name="SubjectType">
/// The subject's type, <c>component</c> or <c>resource</c>; null with <see cref="SubjectId"/>.
/// </param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record PassReleaseDestinationsCommand(string? SubjectType = null, Guid? SubjectId = null)
    : ICommand<PassReleaseDestinationsCommand>;

internal sealed class PassReleaseDestinationsCommandHandler(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    IInstanceSpecRepository specs,
    IComponentRepository components,
    IResourceRepository resources,
    ISoftwareSystemRepository systems,
    IBlueprintRepository blueprints,
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository environmentInstances,
    IPlacementRuleRepository rules,
    IWorkloadInstanceRepository workloadInstances,
    IExecutionTargetRepository targets,
    IArtifactRepository artifacts,
    PromotionPolicyCheck promotionPolicy,
    InstancePolicyCheck policy,
    EnvironmentBuildCheck builds,
    DependencyBuildCheck dependencies,
    ApproverCheck approvers,
    ICurrentPrincipal principal) : IRequestHandler<PassReleaseDestinationsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PassReleaseDestinationsCommand request, CancellationToken cancellationToken)
    {
        var running = request is { SubjectType: { } subjectType, SubjectId: { } subjectId }
            ? await RunningOfAsync(EntityRef.To(subjectType, subjectId), cancellationToken)
            : await workflows.ListRunningAsync(WorkflowType.Release, cancellationToken);

        var releases = running
            .OfType<ReleaseWorkflow>()
            .Where(workflow => workflow.WalksPath)
            .OrderBy(workflow => workflow.CreatedAt)
            .ThenBy(workflow => workflow.Id)
            .ToList();

        var ran = new Dictionary<Guid, IReadOnlyList<GroupExecution>>();

        foreach (var release in releases)
            ran[release.Id] = await executions.ListForAttemptAsync(release.Id, release.LatestAttempt!.Sequence, cancellationToken);

        foreach (var release in releases)
        {
            var others = releases.Where(other => other.Id != release.Id && other.Subject == release.Subject).ToList();

            foreach (var destination in release.EntryGates)
            {
                if (ran[release.Id].FirstOrDefault(execution => execution.GroupKey == destination.Key) is { IsReached: true, IsEnded: false } execution)
                    await PassAsync(release, destination, execution, ran, others, cancellationToken);
            }

            // Reached in the same save that found their destination free, so nothing else takes their placements between.
            do
            {
                WorkflowGraph.Advance(release, ran[release.Id], principal.PrincipalId);
            }
            while (PassExits(release, ran[release.Id]));
        }

        return request.SubjectId ?? Guid.Empty;
    }

    /// <summary>
    /// Passes each exit gate that is reached and not ended, and records what the release did in its environment.
    /// Returns true where it passed one, so that the environments after it can be reached.
    /// </summary>
    private bool PassExits(ReleaseWorkflow release, IReadOnlyList<GroupExecution> ran)
    {
        var passed = false;

        foreach (var exit in release.DestinationStepGroups.Where(gate => gate.Exits))
        {
            if (ran.FirstOrDefault(execution => execution.GroupKey == exit.Key) is not { IsReached: true, IsEnded: false } execution
                || release.EntryOf(exit) is not { } entry)
            {
                continue;
            }

            var done = release.GroupsAt(entry)
                .Where(group => ran.FirstOrDefault(candidate => candidate.GroupKey == group.Key)?.Status == StepStatus.Succeeded)
                .ToList();

            execution.CompleteStep(
                Keys.Exit,
                new ExitDestinationReport(done.Count(group => group is ReleaseStepGroup), done.Count(group => group is TeardownStepGroup)),
                principal.PrincipalId);
            passed = true;
        }

        return passed;
    }

    /// <summary>
    /// The running releases of <paramref name="subject"/>, and of every subject with a destination that waits for it to
    /// be built. The end of work on a subject is what lets those destinations go on. All of each subject's releases are
    /// included, so that its queue is read from all of them.
    /// </summary>
    private async ValueTask<IReadOnlyList<Workflow>> RunningOfAsync(EntityRef subject, CancellationToken ct)
    {
        var waiting = await executions.ListAwaitingDependencyAsync(subject, ct);
        var running = new List<Workflow>();

        foreach (var of in waiting.Select(execution => execution.Subject).Prepend(subject).Distinct())
            running.AddRange(await workflows.ListRunningAsync(WorkflowType.Release, of, ct));

        return running;
    }

    private async ValueTask PassAsync(
        ReleaseWorkflow release,
        DestinationStepGroup destination,
        GroupExecution execution,
        IReadOnlyDictionary<Guid, IReadOnlyList<GroupExecution>> ran,
        IReadOnlyList<ReleaseWorkflow> others,
        CancellationToken ct)
    {
        var by = principal.PrincipalId;
        var environment = await environments.GetAsync(destination.EnvironmentRef.Id, ct)
            ?? throw new NotFoundException("Environment", destination.EnvironmentRef.Id);
        var spec = await specs.GetBySubjectIdAsync(release.Subject.Id, ct)
            ?? throw new NotFoundException("Instance Spec", release.Subject.Id);

        PolicyVerdict? verdict = null;

        async ValueTask<PolicyVerdict> VerdictAsync() =>
            verdict ??= await promotionPolicy.DecideAsync(release, environment, ct);

        var deploys = release.GroupsAt(destination).OfType<ReleaseStepGroup>().ToList();
        var teardowns = release.GroupsAt(destination).OfType<TeardownStepGroup>().ToList();

        // Promotion-time policy, and the people it asks to agree to the release going in: asked once, then waited for.
        if (!destination.Leaves)
        {
            if (execution.FindStep(Keys.Policy) is { Status: StepStatus.Pending })
            {
                var report = new EvaluatePolicyReport(
                    [PolicyEvaluationPhase.PromotionTime], await policy.RecordedAsync(await VerdictAsync(), ct));

                if (report.Blocks)
                {
                    execution.FailStep(Keys.Policy, report.BlockedBecause, by, report);
                    return;
                }

                execution.AskApprovals(
                    Keys.Policy,
                    report,
                    by,
                    await approvers.ShortfallAsync(
                        release, destination, report.Asks, release.FindAttempt(execution.Attempt)?.CreatedById, ct));
            }

            if (execution.FindStep(Keys.Policy) is not { HasPassed: true })
                return;
        }

        if (execution.FindStep(Keys.Destination) is { IsEnded: false })
        {
            var discipline = destination.Leaves ? (ReleaseQueueDiscipline?)null : (await VerdictAsync()).ReleaseQueue;

            if (!destination.Leaves && await QuarantinedAsync(release, ct) is { } quarantined)
            {
                execution.FailStep(Keys.Destination, quarantined, by, new AwaitDestinationReport(discipline));
                return;
            }

            if (await HeldAsync(release, destination, deploys, environment, spec, ct) is { } held)
            {
                execution.WaitStep(Keys.Destination, held, by, new AwaitDestinationReport(discipline));
                return;
            }

            if (!destination.Leaves && await dependencies.WhyAsync(release, destination, environment, spec, ct) is { } dependency)
            {
                if (dependency.Unreadable)
                    execution.FailStep(Keys.Destination, dependency.Reason, by, new AwaitDestinationReport(discipline));
                else
                {
                    execution.WaitForDependency(
                        Keys.Destination, dependency.Reason, dependency.Dependency, dependency.DependencyName,
                        dependency.NothingBuilds, by, new AwaitDestinationReport(discipline));
                }

                return;
            }

            if (await UnbuiltAsync(deploys, environment, ct) is { } unbuilt)
            {
                execution.WaitStep(Keys.Destination, unbuilt, by, new AwaitDestinationReport(discipline));
                return;
            }

            if (discipline is { } queue && Queue(release, destination, queue, ran, others) is { } decision)
            {
                if (decision.SupersededBy is { } newer)
                {
                    execution.Supersede($"Superseded by the newer release of version {VersionOf(newer, spec)}.", by);
                    return;
                }

                foreach (var (older, waiting) in decision.Supersedes)
                    waiting.Supersede($"Superseded by the newer release of version {VersionOf(release, spec)}.", by);

                if (decision.Behind is { } ahead)
                {
                    execution.WaitStep(
                        Keys.Destination,
                        $"Waits behind the release of version {VersionOf(ahead, spec)}.",
                        by,
                        new AwaitDestinationReport(queue, Behind: ahead.Id));
                    return;
                }
            }

            await EnterAsync(release, deploys, environment, spec, ran[release.Id], by, ct);
            await LeaveAsync(release, teardowns, ran[release.Id], by, ct);

            execution.CompleteStep(Keys.Destination, new AwaitDestinationReport(discipline), by);
        }

    }

    /// <summary>
    /// Why a component's release cannot ship its build any further: the build was quarantined, or no longer exists.
    /// Null for a resource's release, and while the build may ship. Quarantine exists to stop a build from shipping, so
    /// it fails the destination rather than making it wait. Lifting a quarantine is a separate decision, and after it a
    /// person retries.
    /// </summary>
    private async ValueTask<string?> QuarantinedAsync(ReleaseWorkflow release, CancellationToken ct)
    {
        if (release.ArtifactRef is not { } built)
            return null;

        if (await artifacts.GetAsync(built.Id, ct) is not { } artifact)
            return "The build this release ships is gone, so it is deployed nowhere else.";

        return artifact.IsDeployable
            ? null
            : $"Build '{artifact.Coordinate}' is {artifact.Status}, so it is deployed nowhere else."
              + (artifact.QuarantineReason is { } reason ? $" {reason}" : string.Empty);
    }

    /// <summary>
    /// Why the environment cannot be entered now, or null: a freeze, a suspension, a provision building a slot the
    /// release deploys to, or other work at a placement it deploys to or takes away.
    /// </summary>
    private async ValueTask<string?> HeldAsync(
        ReleaseWorkflow release,
        DestinationStepGroup destination,
        IReadOnlyList<ReleaseStepGroup> deploys,
        DeliveryEnvironment environment,
        InstanceSpec spec,
        CancellationToken ct)
    {
        if (environment.ReleasesFrozen)
            return ReleaseHoldCheck.Frozen(environment) + " It goes on once the freeze is lifted.";

        if (spec.SuspendsReleasesInto(environment.Id, environment.Stage))
            return ReleaseHoldCheck.Suspended(spec, environment) + " It goes on once they are resumed.";

        if (deploys.Count > 0
            && await builds.WhyAsync(environment, [.. deploys.Select(deploy => deploy.SlotName)], ct) is { } building)
        {
            return building;
        }

        foreach (var group in release.GroupsAt(destination))
        {
            var placement = group.InstanceRef is { } bound
                ? await workloadInstances.GetAsync(bound.Id, ct)
                : await workloadInstances.GetByKeyAsync(release.Subject, environment.Id, group.SlotName, ct);

            if (placement is not null
                && await executions.FindHolderAsync(placement.Id, ct) is { } holder
                && holder.WorkflowId != release.Id)
            {
                return $"Waits for other work in slot '{group.SlotName}' of {environment.Name}.";
            }
        }

        return null;
    }

    /// <summary>
    /// Why the release cannot deploy to some of its slots in the environment yet: they are declared and not built, and
    /// no provision is building them (one that is, is a hold of its own). Null where every slot it deploys to stands, or
    /// is being emptied; a slot being emptied is passed over when the environment is entered.
    /// </summary>
    /// <remarks>
    /// The destination waits rather than passing the slots over, since a release that deployed nowhere there would look
    /// deployed. It waits rather than failing, since what the stages before it deployed stands: failed there, the whole
    /// release read as failed (finding 57 of the AKS install test of 1.0.0). The end of any work on the environment
    /// looks at it again, so a provision that builds the slots lets it go on; a person may abandon it meanwhile.
    /// </remarks>
    private async ValueTask<string?> UnbuiltAsync(
        IReadOnlyList<ReleaseStepGroup> deploys, DeliveryEnvironment environment, CancellationToken ct)
    {
        var unbuilt = new List<string>();

        foreach (var group in deploys)
        {
            if (await environmentInstances.GetForSlotAsync(environment.Id, group.SlotName, ct) is { } slot
                && EnvironmentProvision.AwaitsItsBuild(slot))
            {
                unbuilt.Add($"'{slot.SlotName}'");
            }
        }

        return unbuilt.Count switch
        {
            0 => null,
            1 => $"Slot {unbuilt[0]} of {environment.Name} is not built, and nothing is building it. The release goes on "
                 + "there once the environment's provision has built it.",
            _ => $"Slots {string.Join(" and ", unbuilt)} of {environment.Name} are not built, and nothing is building them. "
                 + "The release goes on there once the environment's provision has built them."
        };
    }

    /// <summary>
    /// Places each slot the release deploys to in the environment, and binds the slot's deploy group to the placement.
    /// A placement is made, or brought up to the release's version with the spec's values resolved. A slot that takes
    /// no rollout now is passed over, with the reason.
    /// </summary>
    private async ValueTask EnterAsync(
        ReleaseWorkflow release,
        IReadOnlyList<ReleaseStepGroup> groups,
        DeliveryEnvironment environment,
        InstanceSpec spec,
        IReadOnlyList<GroupExecution> ran,
        Guid? by,
        CancellationToken ct)
    {
        if (groups.Count == 0)
            return;

        var version = spec.FindVersion(release.SpecVersionRef!.Id)
            ?? throw new NotFoundException("InstanceSpecVersion", release.SpecVersionRef.Id);

        var plan = await DeliveryPlanResolver.BuildAsync(
            release.Subject.Id, release.Subject.Type, specs, components, resources, systems, blueprints, environments,
            environmentInstances, rules, workloadInstances, ct, version.Id);

        var subject = await PlacementContexts.BuildSubjectIdentityAsync(
            release.Subject.Type, release.Subject.Id, components, resources, ct);

        var placements = new DeliveryPlacementResolver(
            specs, components, resources, systems, blueprints, environments, environmentInstances, rules, workloadInstances,
            targets, artifacts);

        foreach (var group in groups)
        {
            var execution = ran.First(candidate => candidate.GroupKey == group.Key);

            if (execution.IsEnded)
                continue;

            var planned = plan.Wanted.FirstOrDefault(wanted =>
                wanted.EnvironmentId == environment.Id
                && string.Equals(wanted.SlotName, group.SlotName, StringComparison.Ordinal));

            if (planned is null)
            {
                execution.MarkInactive($"Version {version.VersionTag} no longer places it in slot '{group.SlotName}'.", by);
                continue;
            }

            var actorId = principal.RequirePrincipalId();
            var outcome = await placements.PlaceAsync(
                spec, version, release.Subject.Type, release.Subject.Id, subject, planned, actorId, ct);

            if (outcome.Instance is not { } placement)
            {
                execution.MarkInactive(
                    outcome.Incomplete.FirstOrDefault() ?? $"Slot '{group.SlotName}' takes no rollout now, so nothing is deployed there.",
                    by);
                continue;
            }

            // What should run here is now the release's build: intent, recorded as the release enters (ADR005).
            if (release.ArtifactRef is { } build && placement.Desired.ArtifactRef != build)
            {
                placement.SetDesiredState(placement.Desired.WithArtifact(build), actorId);
                workloadInstances.Update(placement);
            }

            release.Place(group.Key, placement.ToRef(), by);
        }
    }

    /// <summary>Marks the placements the release takes away from the environment as being taken away.</summary>
    private async ValueTask LeaveAsync(
        ReleaseWorkflow release, IReadOnlyList<TeardownStepGroup> groups, IReadOnlyList<GroupExecution> ran, Guid? by, CancellationToken ct)
    {
        foreach (var group in groups)
        {
            var execution = ran.First(candidate => candidate.GroupKey == group.Key);

            if (execution.IsEnded || await workloadInstances.GetAsync(group.RequireInstance().Id, ct) is not { } placement)
                continue;

            if (placement.Lifecycle is InstanceLifecycle.Terminating or InstanceLifecycle.Terminated)
            {
                execution.MarkInactive("It is already being taken away, or was.", by);
                continue;
            }

            placement.StartTerminating($"Version {VersionOf(release)} no longer places it here.", by);
            workloadInstances.Update(placement);
        }
    }

    private sealed record QueueDecision(
        ReleaseWorkflow? Behind,
        ReleaseWorkflow? SupersededBy,
        IReadOnlyList<(ReleaseWorkflow Release, GroupExecution Waiting)> Supersedes);

    /// <summary>
    /// What the destination's queue decides for <paramref name="release"/> among the other releases of its subject.
    /// </summary>
    private static QueueDecision? Queue(
        ReleaseWorkflow release,
        DestinationStepGroup destination,
        ReleaseQueueDiscipline discipline,
        IReadOnlyDictionary<Guid, IReadOnlyList<GroupExecution>> ran,
        IReadOnlyList<ReleaseWorkflow> others)
    {
        if (discipline == ReleaseQueueDiscipline.Alongside)
            return null;

        var here = others
            .Select(other => (Release: other, At: AtSameDestination(other, destination, ran[other.Id])))
            .Where(entry => entry.At is not null)
            .Select(entry => (entry.Release, State: entry.At!.Value.State, entry.At.Value.Execution))
            .ToList();

        bool Newer(ReleaseWorkflow other) => other.CreatedAt > release.CreatedAt;

        if (discipline == ReleaseQueueDiscipline.NewestWins)
        {
            if (here.FirstOrDefault(entry => Newer(entry.Release) && entry.State != QueueState.NotThere) is { Release: { } newer })
                return new QueueDecision(null, newer, []);

            var going = here.FirstOrDefault(entry => !Newer(entry.Release) && entry.State == QueueState.Going).Release;
            var waiting = here
                .Where(entry => !Newer(entry.Release) && entry.State == QueueState.Waiting)
                .Select(entry => (entry.Release, entry.Execution))
                .ToList();

            return new QueueDecision(going, null, waiting);
        }

        var ahead = here
            .Where(entry => !Newer(entry.Release) && entry.State is QueueState.Waiting or QueueState.Going)
            .OrderBy(entry => entry.Release.CreatedAt)
            .Select(entry => entry.Release)
            .FirstOrDefault();

        return new QueueDecision(ahead, null, []);
    }

    private enum QueueState
    {
        NotThere,
        Waiting,
        Going,
        HasBeen
    }

    /// <summary>
    /// Where <paramref name="other"/> stands in <paramref name="destination"/>'s environment; null where its path does
    /// not enter it.
    /// </summary>
    private static (QueueState State, GroupExecution Execution)? AtSameDestination(
        ReleaseWorkflow other, DestinationStepGroup destination, IReadOnlyList<GroupExecution> ran)
    {
        var theirs = other.EntryGates.FirstOrDefault(candidate =>
            !candidate.Leaves && candidate.EnvironmentRef == destination.EnvironmentRef);

        if (theirs is null || ran.FirstOrDefault(execution => execution.GroupKey == theirs.Key) is not { } execution)
            return null;

        // Not there yet, or there no more: superseded, cancelled, failed or said no to before it deployed.
        if (!execution.IsReached || (execution.IsEnded && !execution.HasPassed))
            return (QueueState.NotThere, execution);

        if (execution.FindStep(Keys.Destination) is not { HasPassed: true })
            return (QueueState.Waiting, execution);

        var deploying = other.GroupsAt(theirs)
            .OfType<ReleaseStepGroup>()
            .Any(group => ran.FirstOrDefault(candidate => candidate.GroupKey == group.Key) is { IsEnded: false });

        return (deploying ? QueueState.Going : QueueState.HasBeen, execution);
    }

    private static string VersionOf(ReleaseWorkflow release, InstanceSpec? spec = null) =>
        release.SpecVersionRef is { } version && spec?.FindVersion(version.Id) is { } found
            ? found.VersionTag
            : release.SpecVersionRef?.Id.ToString() ?? release.Id.ToString();
}

// ── People at a destination ──

/// <summary>
/// A person decides whether a release enters a destination where promotion-time policy asks for approvers (ADR006). In
/// one call, the person approves or rejects each policy they decide. The decider is the calling principal. The person
/// the release was made as never decides it: the person who asked for it, or who published a resource's version.
/// </summary>
/// <remarks>
/// A rejection of any policy stops the release here, whatever the other decisions are. Approval is refused while the
/// environment is frozen or the subject's releases are suspended there (ADR015). Deciding a release takes the same
/// approve permission as a plan's approval: one permission for every approval (ADR006).
/// </remarks>
/// <param name="Decisions">Each policy decided: <c>Approve</c> or <c>Reject</c>.</param>
/// <param name="Comment">Recorded with each approval.</param>
/// <param name="Reason">Why the release goes no further; required where any decision is <c>Reject</c>.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsApprove)]
public sealed record DecideDestinationCommand(
    Guid GroupExecutionId,
    IReadOnlyList<PolicyDecisionInput> Decisions,
    string? Comment = null,
    string? Reason = null) : ICommand<DecideDestinationCommand>;

internal sealed class DecideDestinationCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    SubjectRepositories subjects,
    ReleaseHoldCheck holds,
    ApproverCheck approvers,
    IOwnershipGuard ownership,
    ICurrentPrincipal principal) : IRequestHandler<DecideDestinationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DecideDestinationCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var decisions = RequestMapping.ToDecisions(request.Decisions);
        var (execution, workflow, destination) = await DestinationActContext.LoadAsync(
            request.GroupExecutionId, executions, workflows, subjects, ownership, cancellationToken);

        if (PolicyDecisions.AlreadyDecided(execution, Keys.Policy, decisions))
            return execution.Id;

        if (decisions.All(decision => decision.Agrees)
            && await holds.WhyAsync([workflow.Subject.Id], destination.EnvironmentRef.Id, cancellationToken) is { } held)
        {
            throw new OrchestratorDomainException(held);
        }

        execution.Decide(
            Keys.Policy,
            decisions,
            actorId,
            request.Comment,
            request.Reason,
            await approvers.StandingOfAsync(workflow, destination, actorId, cancellationToken),
            workflow.FindAttempt(execution.Attempt)?.CreatedById);

        return execution.Id;
    }
}

/// <summary>
/// What a person's act at a release's destination works from. It is loaded only after a check that the person reaches
/// what the release releases.
/// </summary>
internal sealed record DestinationActContext(GroupExecution Execution, ReleaseWorkflow Workflow, DestinationStepGroup Destination)
{
    public static async ValueTask<DestinationActContext> LoadAsync(
        Guid id,
        IGroupExecutionRepository executions,
        IWorkflowReader workflows,
        SubjectRepositories subjects,
        IOwnershipGuard ownership,
        CancellationToken ct)
    {
        var execution = await executions.GetAsync(id, ct) ?? throw new NotFoundException("GroupExecution", id);

        if (await workflows.GetAsync(execution.WorkflowId, ct) is not ReleaseWorkflow workflow
            || workflow.FindGroup(execution.GroupKey) is not DestinationStepGroup destination)
        {
            throw new OrchestratorDomainException($"Group '{execution.GroupKey}' is not a release's destination.");
        }

        await EnsureReachesAsync(workflow, subjects, ownership, ct);
        return new DestinationActContext(execution, workflow, destination);
    }

    /// <summary>
    /// Refuses a person who does not reach the component or the resource that <paramref name="release"/> releases.
    /// </summary>
    public static async ValueTask EnsureReachesAsync(
        ReleaseWorkflow release, SubjectRepositories subjects, IOwnershipGuard ownership, CancellationToken ct)
    {
        if (release.Subject.Type == CatalogEntityTypes.Component)
            await SubjectReachCheck.EnsureReachesComponentAsync(subjects.Components, ownership, release.Subject.Id, ct);
        else
            await SubjectReachCheck.EnsureReachesResourceAsync(subjects.Resources, ownership, release.Subject.Id, ct);
    }
}

// ── Triggers ──

/// <summary>Looks at the destinations of running releases along a path, in this service.</summary>
internal sealed class ReleaseDestinationsTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.ReleaseDestinations;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        acting.TurnOn();

        var request = (ReleaseDestinationsRequest)argument;

        await mediator.Send(new PassReleaseDestinationsCommand(request.SubjectType, request.SubjectId), cancellationToken);
    }
}
