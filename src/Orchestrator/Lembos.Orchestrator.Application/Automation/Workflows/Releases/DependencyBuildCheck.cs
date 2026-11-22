using Lembos.Core.Automation;
using Lembos.Orchestrator.Application.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>What <see cref="DependencyBuildCheck"/> found holding a release at a destination.</summary>
/// <param name="Dependency">The component or resource it waits for.</param>
/// <param name="NothingBuilds">Whether no work is building it there, so only a person can end the wait.</param>
/// <param name="Unreadable">
/// Whether it is placed in several other slots of the environment, so nobody can tell which one to read. The wait
/// cannot end by itself, so the destination fails.
/// </param>
public sealed record DependencyBuildReport(
    EntityRef Dependency,
    string DependencyName,
    string Reason,
    bool NothingBuilds = false,
    bool Unreadable = false);

/// <summary>
/// Says why a release entering a destination waits for something it reads to be built there. That is a component or
/// resource whose outputs the release's version reads, in a slot that the release deploys to there (ADR015).
/// </summary>
/// <remarks>
/// <para>
/// <b>Read once, when the destination is entered.</b> A release deploys with the dependency's outputs as they are when
/// its destination is entered. A release that enters before the dependency is built deploys with nothing to read, so
/// it fails or runs on defaults. It does not pick up the outputs when they arrive later (ADR014). So the destination
/// waits, whatever its queue's discipline, and the end of the dependency's work lets it go on.
/// </para>
/// <para>
/// <b>Work made before it, or no build at all.</b> Where the dependency stands, only its work made before this release
/// holds the release. Work made later never holds a release that is already going, so two releases never wait on each
/// other. Where the dependency does not stand, the release waits until something builds it, and says what to do.
/// </para>
/// <para>
/// <b>The instance the reference binds to</b> (<see cref="DependencyBindingResolver"/>), the same one that the deploy
/// reads. A dependency placed in several other slots binds to none. The destination then fails rather than wait for
/// nothing.
/// </para>
/// </remarks>
public sealed class DependencyBuildCheck(
    IWorkflowReader workflows,
    IGroupExecutionReader executions,
    IWorkloadInstanceReader workloadInstances,
    IComponentReader components,
    IResourceReader resources)
{
    internal async Task<DependencyBuildReport?> WhyAsync(
        ReleaseWorkflow release,
        DestinationStepGroup destination,
        DeliveryEnvironment environment,
        InstanceSpec spec,
        CancellationToken ct)
    {
        if (release.SpecVersionRef is not { } versionRef || spec.FindVersion(versionRef.Id) is not { } version)
            return null;

        var slots = release.GroupsAt(destination)
            .OfType<ReleaseStepGroup>()
            .Select(group => group.SlotName)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        foreach (var slot in slots)
        {
            foreach (var dependency in ReadIn(version, environment, slot))
            {
                if (await HoldAsync(release, dependency, environment, slot, ct) is { } held)
                    return held;
            }
        }

        return null;
    }

    /// <summary>The components and resources whose outputs the version reads in <paramref name="slot"/>.</summary>
    private static IEnumerable<EntityRef> ReadIn(InstanceSpecVersion version, DeliveryEnvironment environment, string slot) =>
        version.ValuesFor(environment.ToRef(), slot)
            .SelectMany(value => value.Expression.Reads)
            .OfType<DependencyReference>()
            .Select(reference => reference.Entry)
            .Distinct()
            .OrderBy(target => target.Id);

    private async ValueTask<DependencyBuildReport?> HoldAsync(
        ReleaseWorkflow release,
        EntityRef dependency,
        DeliveryEnvironment environment,
        string slot,
        CancellationToken ct)
    {
        var binding = await DependencyBindingResolver.ForAsync(dependency, environment.Id, slot, workloadInstances, ct);
        var name = await NameAsync(dependency, ct);
        var where = $"slot '{slot}' of {environment.Name}";

        if (binding.IsAmbiguous)
        {
            return new DependencyBuildReport(
                dependency, name,
                $"{name} is placed in slots {string.Join(", ", binding.OtherSlots.Select(other => $"'{other}'"))} of "
                + $"{environment.Name} and not in '{slot}', so which one to read cannot be told. Place it in '{slot}', or "
                + "in one slot only, then retry.",
                Unreadable: true);
        }

        var stands = binding.Instance?.Deployment is not null;

        if (await BuildingAsync(release, dependency, environment, slot, binding.Instance?.SlotName, stands, ct) is { } work)
        {
            return new DependencyBuildReport(
                dependency, name,
                $"Waits for {name} to be built in {where}: {work} has not finished there. It goes on once it has.");
        }

        if (stands)
            return null;

        return new DependencyBuildReport(
            dependency, name,
            $"Waits for {name} to be built in {where}: nothing has built it there yet. Release {name} there, or publish a "
            + $"version of {await NameAsync(release.Subject, ct)} that does not read its outputs.",
            NothingBuilds: true);
    }

    /// <summary>
    /// The work on <paramref name="dependency"/> that will change it where it is read, written as a sentence names it;
    /// null where no such work is going. Where the dependency stands, only work made before <paramref name="release"/>
    /// counts.
    /// </summary>
    /// <param name="boundSlot">The slot of the instance it binds to now; null where it binds to none yet.</param>
    private async ValueTask<string?> BuildingAsync(
        ReleaseWorkflow release,
        EntityRef dependency,
        DeliveryEnvironment environment,
        string slot,
        string? boundSlot,
        bool stands,
        CancellationToken ct)
    {
        var running = (await workflows.ListRunningAsync(WorkflowType.Release, dependency, ct))
            .Concat(await workflows.ListRunningAsync(WorkflowType.Provision, dependency, ct))
            .OfType<InstanceWorkflow>()
            .Where(workflow => !stands || workflow.CreatedAt < release.CreatedAt)
            .OrderBy(workflow => workflow.CreatedAt);

        foreach (var workflow in running)
        {
            var ran = await executions.ListForAttemptAsync(workflow.Id, workflow.LatestAttempt!.Sequence, ct);

            // Its own slot, the slot it binds to now, or — bound to none yet — wherever in the environment it is placed.
            var changesIt = workflow.InstanceStepGroups.Any(group =>
                group is ReleaseStepGroup or ProvisionStepGroup
                && group.EnvironmentRef.Id == environment.Id
                && (group.SlotName == slot || group.SlotName == boundSlot || boundSlot is null)
                && ran.FirstOrDefault(execution => execution.GroupKey == group.Key) is { IsEnded: false });

            if (changesIt)
            {
                return workflow is ReleaseWorkflow { WalksPath: true, Name: { } named }
                    ? $"its release '{named}'"
                    : "work on it";
            }
        }

        return null;
    }

    private async ValueTask<string> NameAsync(EntityRef subject, CancellationToken ct) =>
        subject.Type switch
        {
            CatalogEntityTypes.Component => (await components.GetAsync(subject.Id, ct))?.Name.ToString(),
            CatalogEntityTypes.Resource => (await resources.GetAsync(subject.Id, ct))?.Name.ToString(),
            _ => null
        } ?? subject.ToString();
}
