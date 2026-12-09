using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>
/// Reads a component's and a resource's releases in the shape a release has (ADR015). Each release is a release
/// workflow along a path. This reader works out its outcome and where it waits from the workflow's groups.
/// </summary>
/// <remarks>
/// <b>The server works this out, never the page.</b> How a destination stands — waiting for approval, behind another
/// release, deploying, deployed — is read here from its group's steps. A page only draws the outcome.
/// </remarks>
internal sealed class ReleaseReader(
    IWorkflowReader workflows,
    IGroupExecutionReader executions,
    IComponentReader components,
    IResourceReader resources,
    IInstanceSpecReader specs,
    IEnvironmentReader environments)
{
    internal const string EntityType = "Release";

    private readonly Dictionary<Guid, DeliveryEnvironment?> _environments = [];

    /// <summary>One release; null where the id is not a release along a path.</summary>
    public async ValueTask<ReleaseModel?> FindAsync(Guid id, CancellationToken ct) =>
        await workflows.GetAsync(id, ct) is ReleaseWorkflow { WalksPath: true } workflow ? await ReadAsync(workflow, ct) : null;

    /// <summary>The release called <paramref name="name"/>; null where there is none.</summary>
    public async ValueTask<ReleaseModel?> FindByNameAsync(string name, CancellationToken ct) =>
        await workflows.FindReleaseAsync(name, ct) is { } workflow ? await ReadAsync(workflow, ct) : null;

    /// <summary>Every release that ships the build <paramref name="artifactId"/>, newest first.</summary>
    public async ValueTask<IReadOnlyList<ReleaseModel>> ListOfArtifactAsync(Guid artifactId, CancellationToken ct)
    {
        var read = new List<ReleaseModel>();

        foreach (var workflow in await workflows.ListReleasesOfAsync(
                     EntityRef.To(InfrastructureEntityTypes.Artifact, artifactId), ct))
        {
            if (workflow.WalksPath && await ReadAsync(workflow, ct) is { } release)
                read.Add(release);
        }

        return read;
    }

    /// <summary>One release; null where the subject it releases no longer exists.</summary>
    private async ValueTask<ReleaseModel?> ReadAsync(ReleaseWorkflow workflow, CancellationToken ct)
    {
        CatalogEntity? subject = workflow.Subject.Type == CatalogEntityTypes.Component
            ? await components.GetAsync(workflow.Subject.Id, ct)
            : await resources.GetAsync(workflow.Subject.Id, ct);

        if (subject is null)
            return null;

        var spec = await specs.GetBySubjectIdAsync(subject.Id, ct);
        var attempt = workflow.LatestAttempt!;
        var ran = (await executions.ListForAttemptAsync(workflow.Id, attempt.Sequence, ct))
            .ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal);

        var destinations = DestinationsOf(workflow, ran);
        var version = workflow.SpecVersionRef is { } versionRef ? spec?.FindVersion(versionRef.Id) : null;
        var name = workflow.Name is { } stored
            ? QualifiedName.Parse(stored)
            : ReleaseNameResolver.NameOf(subject.Name, version?.VersionTag ?? "unknown");
        var reached = workflow.InstanceStepGroups
            .Select(group => ran.GetValueOrDefault(group.Key))
            .Where(execution => execution is { IsReached: true })
            .ToList();
        var waiting = destinations.FirstOrDefault(destination => destination.WaitingReason is not null);

        return new ReleaseModel(
            workflow.Id,
            name.Namespace,
            name.Name,
            name.ToString(),
            workflow.ReachedProductionAt is null ? ReleaseStatus.Ready : ReleaseStatus.Released,
            subject.OwnerId,
            subject switch
            {
                Component component => component.SoftwareSystemId,
                Resource resource => resource.SoftwareSystemId,
                _ => null
            },
            workflow.Description ?? (workflow.ArtifactRef is null ? $"Publishing {subject.Name} {version?.VersionTag}." : null),
            await HighestStageOfAsync(workflow, ran, ct),
            workflow.CreatedAt,
            workflow.ReachedProductionAt,
            [new ReleaseItemDto(subject.Id, workflow.Subject.Type, workflow.ArtifactRef?.Id, workflow.SpecVersionRef?.Id ?? Guid.Empty)],
            new AuditDto(
                workflow.CreatedAt,
                workflow.CreatedById is { } by ? new ActorDto(by, null, ActorType.User) : null,
                workflow.LastModifiedAt,
                workflow.LastModifiedById is { } changedBy ? new ActorDto(changedBy, null, ActorType.User) : null,
                workflow.ConcurrencyToken),
            OutcomeOf(attempt.Status, destinations),
            workflow.Subject.Type,
            waiting?.NodeKey,
            waiting?.WaitingReason,
            reached.Count,
            reached.Select(execution => execution!.ReachedAt).Min(),
            reached.Count > 0 && reached.All(execution => execution!.IsEnded)
                ? reached.Select(execution => execution!.EndedAt).Max()
                : null);
    }

    // ── Destinations ──

    /// <summary>Where a release stands at one destination of its path, or at one group behind it.</summary>
    private enum Standing
    {
        Blocked,
        Skipped,
        InFlight,
        Queued,
        AwaitingApproval,
        Reached,
        Failed,
        Rejected,
        Cancelled,
        Superseded
    }

    /// <summary>How a destination stands, and why it waits where a step of its gate is waiting.</summary>
    private sealed record DestinationStanding(string NodeKey, Standing State, string? WaitingReason);

    /// <summary>
    /// Each destination the path enters, in the order it enters them. Each one is read from its gate and the groups
    /// behind it.
    /// </summary>
    private static IReadOnlyList<DestinationStanding> DestinationsOf(
        ReleaseWorkflow workflow,
        IReadOnlyDictionary<string, GroupExecution> ran) =>
        [
            .. workflow.EntryGates.Select(destination =>
            {
                var execution = ran.GetValueOrDefault(destination.Key);
                var groups = workflow.GroupsAt(destination)
                    .Select(group => ran.GetValueOrDefault(group.Key) is { } groupExecution
                        ? StateOf(groupExecution.IsReached ? groupExecution.Status : null)
                        : Standing.Blocked)
                    .ToList();

                return new DestinationStanding(
                    destination.NodeKey ?? destination.Key,
                    StateOf(execution, groups),
                    execution?.Steps.FirstOrDefault(step => step.Status == StepStatus.Waiting)?.Reason);
            })
        ];

    /// <summary>How a destination stands: its gate's own steps until they pass, then the groups behind it.</summary>
    private static Standing StateOf(GroupExecution? execution, IReadOnlyList<Standing> groups)
    {
        if (execution is null || !execution.IsReached)
            return execution?.Status == StepStatus.Inactive ? Standing.Skipped : Standing.Blocked;

        if (!execution.HasPassed)
        {
            return execution.Status switch
            {
                StepStatus.Failed => Standing.Failed,
                StepStatus.Rejected => Standing.Rejected,
                StepStatus.Cancelled => Standing.Cancelled,
                StepStatus.Superseded => Standing.Superseded,
                _ when execution.FindStep(Keys.Policy) is { Status: StepStatus.Waiting } => Standing.AwaitingApproval,
                _ when execution.FindStep(Keys.Destination)?.Report is AwaitDestinationReport { Behind: not null } => Standing.Queued,
                _ => Standing.Blocked
            };
        }

        return groups.Count == 0 ? Standing.Reached : RollUp(groups);
    }

    private static Standing StateOf(StepStatus? status) => status switch
    {
        null or StepStatus.Pending => Standing.Blocked,
        StepStatus.Running => Standing.InFlight,
        StepStatus.Waiting => Standing.AwaitingApproval,
        StepStatus.Succeeded => Standing.Reached,
        StepStatus.Inactive or StepStatus.Skipped => Standing.Skipped,
        StepStatus.Failed => Standing.Failed,
        StepStatus.Rejected => Standing.Rejected,
        StepStatus.Cancelled => Standing.Cancelled,
        StepStatus.Superseded => Standing.Superseded,
        _ => Standing.Blocked
    };

    /// <summary>
    /// Combines several states into one. What needs somebody comes first, then what is going, then what is done.
    /// </summary>
    private static Standing RollUp(IReadOnlyList<Standing> states)
    {
        foreach (var first in (Standing[])[
                     Standing.Failed, Standing.AwaitingApproval, Standing.Queued, Standing.Superseded, Standing.InFlight,
                     Standing.Rejected, Standing.Cancelled])
        {
            if (states.Contains(first))
                return first;
        }

        if (states.Count > 0 && states.All(state => state is Standing.Reached or Standing.Skipped))
            return states.All(state => state == Standing.Skipped) ? Standing.Skipped : Standing.Reached;

        return states.Any(state => state is Standing.Reached or Standing.Skipped) ? Standing.InFlight : Standing.Blocked;
    }

    // ── The release as a whole ──

    /// <summary>How the release stands as a whole, in the words a release's outcome uses.</summary>
    private static ReleaseProgress OutcomeOf(AttemptStatus status, IReadOnlyList<DestinationStanding> destinations)
    {
        var reachedSome = destinations.Any(destination => destination.State == Standing.Reached);

        return status switch
        {
            AttemptStatus.Succeeded => ReleaseProgress.Deployed,
            AttemptStatus.Superseded => ReleaseProgress.Superseded,
            AttemptStatus.Cancelled => reachedSome ? ReleaseProgress.PartlyDeployed : ReleaseProgress.Abandoned,
            AttemptStatus.Rejected => reachedSome ? ReleaseProgress.PartlyDeployed : ReleaseProgress.Rejected,
            AttemptStatus.Failed => reachedSome ? ReleaseProgress.PartlyDeployed : ReleaseProgress.Failed,
            _ when destinations.Any(destination => destination.State == Standing.AwaitingApproval) => ReleaseProgress.AwaitingApproval,
            _ when destinations.Any(destination => destination.State == Standing.Queued) => ReleaseProgress.Queued,
            _ when destinations.Any(destination => destination.State == Standing.InFlight) => ReleaseProgress.InProgress,
            _ when destinations.Any(destination => destination.WaitingReason is not null) => ReleaseProgress.Waiting,
            _ => ReleaseProgress.InProgress
        };
    }

    /// <summary>The highest stage the release has deployed in, by its environments' order.</summary>
    private async ValueTask<string?> HighestStageOfAsync(
        ReleaseWorkflow workflow,
        IReadOnlyDictionary<string, GroupExecution> ran,
        CancellationToken ct)
    {
        EnvironmentStage? highest = null;

        foreach (var destination in workflow.EntryGates.Where(destination =>
                     !destination.Leaves
                     && workflow.GroupsAt(destination).OfType<ReleaseStepGroup>()
                         .Any(group => ran.GetValueOrDefault(group.Key)?.Status == StepStatus.Succeeded)))
        {
            if ((await EnvironmentAsync(destination.EnvironmentRef.Id, ct))?.Stage is { } stage
                && (highest is null || stage.Order > highest.Order))
            {
                highest = stage;
            }
        }

        return highest?.Value;
    }

    private async ValueTask<DeliveryEnvironment?> EnvironmentAsync(Guid id, CancellationToken ct)
    {
        if (!_environments.TryGetValue(id, out var environment))
            _environments[id] = environment = await environments.GetAsync(id, ct);

        return environment;
    }
}
