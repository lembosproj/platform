using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>Lays out a component's or a resource's release from its version's path and placements.</summary>
internal sealed class ReleaseWorkflowStarter(
    IEnvironmentReader environments,
    IEnvironmentInstanceReader environmentInstances,
    IBlueprintReader blueprints,
    IWorkloadInstanceReader workloadInstances,
    IInstanceSpecReader specs,
    IComponentReader components,
    IStateFileReader stateFiles)
{
    private readonly Dictionary<Guid, DeliveryEnvironment?> _environments = [];

    /// <summary>
    /// Adds <paramref name="release"/> with a group execution per group. The first destinations are reached as they are
    /// made, and reaching them asks for them to be looked at.
    /// </summary>
    public static Guid Make(ReleaseWorkflow release, IWorkflowRepository workflows, IGroupExecutionRepository executions, Guid? byId)
    {
        workflows.Add(release);

        foreach (var group in release.Groups)
            executions.Add(new GroupExecution(release, release.LatestAttempt!, group, byId));

        return release.Id;
    }

    /// <summary>
    /// The release's groups, one environment at a time, in the order the path enters the environments. Each environment
    /// has its entry gate, after the exit gates of the environments it is entered from. It has a deploy group per slot
    /// the version places there, after the entry gate and the slots that slot depends on. It has a teardown group per
    /// placement the version no longer names there, after the deploys. Its exit gate comes after all of them. Then come
    /// the groups of each environment that the version leaves altogether: an entry gate, its teardown groups and an
    /// exit gate.
    /// </summary>
    /// <param name="artifactRef">The build a component's release ships; null for a resource's.</param>
    public async ValueTask<IReadOnlyList<StepGroup>> GroupsAsync(
        InstanceSpec spec,
        InstanceSpecVersion version,
        ReleaseGraph path,
        DeliveryPlanDto plan,
        EntityRef? artifactRef,
        CancellationToken ct)
    {
        var versionRef = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, version.Id);
        var level = spec.Type == InstanceSpecType.Component ? InstanceType.Component : InstanceType.Resource;

        var departures = (await ReleaseDepartureResolver.OfVersionAsync(
                spec, version, path, workloadInstances, specs, environments, components, stateFiles, ct))
            .Where(departure => departure.Action is ReleaseDepartureAction.Destroy or ReleaseDepartureAction.Uninstall)
            .ToLookup(departure => departure.EnvironmentId);

        var groups = new List<StepGroup>();
        var exitOf = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var node in InOrder(path))
        {
            if (await EnvironmentAsync(node.EnvironmentRef.Id, ct) is not { } environment)
                continue;

            var after = path.Edges
                .Where(edge => edge.ToKey == node.Key && edge.FromKey is not null && exitOf.ContainsKey(edge.FromKey))
                .Select(edge => exitOf[edge.FromKey!])
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var leaving = await LeavingAsync(departures[environment.Id], level, ct);
            var entry = DestinationStepGroup.Entering(
                node.Key, environment.ToRef(), environment.Name.ToString(), environment.Stage.IsProduction, after);

            var deploys = await DeploysAsync(
                entry, environment, plan, level, versionRef, artifactRef,
                version.Intent?.EntryFor(environment.ToRef())?.SlotRounds, ct);
            var exit = Lay(groups, entry, deploys, leaving, environment);

            exitOf[node.Key] = exit.Key;
        }

        // Environments off the path where the version still has placements: they are taken away.
        foreach (var departing in departures.Where(departing => path.Nodes.All(node => node.EnvironmentRef.Id != departing.Key)))
        {
            if (await EnvironmentAsync(departing.Key, ct) is not { } environment)
                continue;

            var leaving = await LeavingAsync(departing, level, ct);

            if (leaving.Count > 0)
                Lay(groups, DestinationStepGroup.Leaving(environment.ToRef(), environment.Name.ToString()), [], leaving, environment);
        }

        return groups;
    }

    /// <summary>
    /// Adds one environment's groups: the entry gate, the deploys, the teardowns and the exit gate. The teardowns come
    /// after the deploys that no other deploy there follows. The exit gate comes after the groups that nothing else
    /// there follows. Returns the exit gate.
    /// </summary>
    private static DestinationStepGroup Lay(
        List<StepGroup> groups,
        DestinationStepGroup entry,
        IReadOnlyList<ReleaseStepGroup> deploys,
        IReadOnlyList<Func<DestinationStepGroup, IReadOnlyList<string>, TeardownStepGroup>> leaving,
        DeliveryEnvironment environment)
    {
        var lastDeploys = deploys
            .Where(deploy => deploys.All(other => !other.DependsOn.Contains(deploy.Key, StringComparer.Ordinal)))
            .Select(deploy => deploy.Key)
            .ToList();

        var teardowns = leaving.Select(make => make(entry, lastDeploys)).ToList();
        var exit = DestinationStepGroup.Exiting(
            entry, environment.Name.ToString(), teardowns.Count > 0 ? [.. teardowns.Select(teardown => teardown.Key)] : lastDeploys);

        groups.Add(entry);
        groups.AddRange(deploys);
        groups.AddRange(teardowns);
        groups.Add(exit);

        return exit;
    }

    /// <summary>
    /// A deploy group per slot the version places in the environment. The groups follow the version's own rounds for
    /// the stage where the version set them (<see cref="SlotOrder.WaitsInRounds"/>). Otherwise they follow the slots
    /// each one depends on in the environment's version in force (<see cref="SlotOrder.WaitsFor"/>). A slot that is not
    /// built yet is laid out too: the environment's entry gate waits for its provision to build it. A slot that is
    /// being emptied, or no longer exists, is left out.
    /// </summary>
    /// <param name="rounds">The stage's own rounds (ADR015); null to follow the environment's order.</param>
    private async ValueTask<IReadOnlyList<ReleaseStepGroup>> DeploysAsync(
        DestinationStepGroup entry,
        DeliveryEnvironment environment,
        DeliveryPlanDto plan,
        InstanceType level,
        EntityRef versionRef,
        EntityRef? artifactRef,
        IReadOnlyList<IReadOnlyList<string>>? rounds,
        CancellationToken ct)
    {
        var slots = new List<(SlotInstance Slot, BlueprintVersion BlueprintVersion)>();

        foreach (var wanted in plan.Wanted.Concat(plan.Unbuilt).Where(wanted => wanted.EnvironmentId == environment.Id))
        {
            if (await environmentInstances.GetForSlotAsync(environment.Id, wanted.SlotName, ct) is { } slot
                && !EnvironmentProvision.IsLeftOut(slot)
                && await blueprints.GetVersionByIdAsync(wanted.BlueprintVersionId, ct) is { } blueprintVersion
                && slots.All(known => known.Slot.SlotName != slot.SlotName))
            {
                slots.Add((slot, blueprintVersion));
            }
        }

        var names = slots.Select(entry => entry.Slot.SlotName).ToList();
        var waitsFor = rounds is null
            ? SlotOrder.WaitsFor(environment.EffectiveVersion?.Slots.Select(slot => slot.ToOrdered()).ToList() ?? [], names)
            : SlotOrder.WaitsInRounds(rounds, names);
        var ordered = SlotOrder.Rounds(names.Select(name => new OrderedSlot(name, waitsFor[name])));

        return
        [
            .. ordered.SelectMany(round => round).Select(name =>
            {
                var (slot, blueprintVersion) = slots.First(entry => entry.Slot.SlotName == name);

                return ReleaseStepGroup.AtDestination(
                    entry,
                    level,
                    slot.SlotName,
                    BlueprintToolResolver.TypeOf(blueprintVersion),
                    EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
                    slot.Desired.EnvironmentVersionRef
                    ?? (environment.EffectiveVersion is { } effective
                        ? EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, effective.Id)
                        : null),
                    versionRef,
                    artifactRef,
                    [.. waitsFor[name].Select(before => ReleaseStepGroup.KeyAt(entry.NodeKey!, before))]);
            })
        ];
    }

    /// <summary>
    /// How to make the teardown of each placement that the version no longer names in an environment, once its entry
    /// gate is made. A component's placement is uninstalled, and a resource's placement is destroyed. A resource that
    /// its retention protects, or that something standing depends on, is left standing and read as kept.
    /// </summary>
    private async ValueTask<IReadOnlyList<Func<DestinationStepGroup, IReadOnlyList<string>, TeardownStepGroup>>> LeavingAsync(
        IEnumerable<ReleaseDeparture> departures, InstanceType level, CancellationToken ct)
    {
        var leaving = new List<Func<DestinationStepGroup, IReadOnlyList<string>, TeardownStepGroup>>();

        foreach (var departure in departures)
        {
            if (await TeardownAsync(departure, level, ct) is { } teardown)
                leaving.Add(teardown);
        }

        return leaving;
    }

    /// <summary>
    /// The teardown of one placement that the version no longer names, built the same way as what stands there was
    /// built. Null where retention asks for a snapshot that the blueprint cannot take; the placement is then left
    /// standing.
    /// </summary>
    private async ValueTask<Func<DestinationStepGroup, IReadOnlyList<string>, TeardownStepGroup>?> TeardownAsync(
        ReleaseDeparture departure, InstanceType level, CancellationToken ct)
    {
        if (await workloadInstances.GetAsync(departure.WorkloadInstanceId, ct) is not { } placement)
            return null;

        var standing = placement.Deployment;
        var blueprintVersionRef = standing?.BlueprintVersionRef ?? placement.Desired.BlueprintVersionRef;

        if (await blueprints.GetVersionByIdAsync(blueprintVersionRef.Id, ct) is not { } blueprintVersion)
            return null;

        var snapshot = departure.Retention?.SnapshotBeforeDecommission == true;

        if (snapshot && !blueprintVersion.ReadsSnapshotBeforeDestroy)
            return null;

        return (entry, after) => TeardownStepGroup.Departing(
            entry,
            level,
            placement.ToRef(),
            placement.SlotName,
            standing?.ToolType ?? BlueprintToolResolver.TypeOf(blueprintVersion),
            blueprintVersionRef,
            standing?.EnvironmentVersionRef ?? placement.Desired.EnvironmentVersionRef,
            standing?.SpecVersionRef ?? placement.Desired.InstanceSpecVersionRef,
            departure.Grace,
            snapshot,
            after);
    }

    /// <summary>
    /// The path's nodes in an order that its edges allow. Each node comes after every node it is entered from, so the
    /// groups that follow a node are laid out after it.
    /// </summary>
    private static IReadOnlyList<ReleaseNode> InOrder(ReleaseGraph path)
    {
        var ordered = new List<ReleaseNode>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var remaining = path.Nodes.ToList();

        while (remaining.Count > 0)
        {
            var ready = remaining
                .Where(node => path.Edges
                    .Where(edge => edge.ToKey == node.Key && edge.FromKey is not null)
                    .All(edge => placed.Contains(edge.FromKey!)))
                .ToList();

            // A path is checked for cycles when it is published, so nothing is left behind here.
            if (ready.Count == 0)
                break;

            foreach (var node in ready)
            {
                ordered.Add(node);
                placed.Add(node.Key);
                remaining.Remove(node);
            }
        }

        return ordered;
    }

    private async ValueTask<DeliveryEnvironment?> EnvironmentAsync(Guid id, CancellationToken ct)
    {
        if (!_environments.TryGetValue(id, out var environment))
            _environments[id] = environment = await environments.GetAsync(id, ct);

        return environment;
    }
}
