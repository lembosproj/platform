using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// Whether the targets that an environment version names can carry what its blueprint builds. Each target must exist
/// and take work, and every slot must have a target under each key that a level needs (ADR011). The level says what it
/// needs, and the version says which target answers it. This check only reports.
/// </summary>
/// <remarks>
/// It is checked at publish and not at a provision, because everything placed on a version pins it. A key that no
/// target answers would only show up the next time a slot was built, and all work there would fail the same way.
/// </remarks>
internal static class EnvironmentTargetReadinessCheck
{
    public static string Summary(EnvironmentVersion version)
    {
        var keys = version.Targets.Select(target => target.Key.ToString()).Order(StringComparer.Ordinal);
        var slots = version.AllowsCrossTargetSlots ? "A slot may name its own." : "Every slot shares them.";

        return $"It reaches {string.Join(", ", keys)}. {slots}";
    }

    public static async ValueTask<IReadOnlyList<ReadinessItem>> ProblemsAsync(
        EnvironmentVersion version,
        EnvironmentBlueprintVersion? blueprintVersion,
        IExecutionTargetReader targets,
        CancellationToken ct)
    {
        List<ReadinessItem> items = [];

        foreach (var reference in version.Targets.Concat(version.Slots.SelectMany(slot => slot.Targets))
                     .Select(target => target.TargetRef).Distinct())
        {
            var target = await targets.GetAsync(reference.Id, ct);

            if (target is null)
                items.Add(Blocked($"It names execution target '{reference.Id}', which no longer exists."));
            else if (target.Status == ExecutionTargetStatus.Decommissioned)
                items.Add(Blocked($"'{target.Name}' is decommissioned, so nothing could be built there."));
            else if (!target.IsAcceptingWork)
                items.Add(new ReadinessItem(EnvironmentSections.RunsOn, ReadinessStatus.Caution,
                    $"'{target.Name}' is {target.Status} and takes no new work until it is active again."));
        }

        if (blueprintVersion is null)
            return items;

        var buildsCluster = blueprintVersion.Generates(ExecutionTargetType.KubernetesCluster);

        // Two answers for one provider configuration: the cluster the blueprint builds, and one named here.
        if (buildsCluster && version.Slots.Any(slot => version.EffectiveTargetFor(slot, TargetKey.Cluster) is not null))
        {
            items.Add(Blocked(
                $"It names a cluster as {TargetKey.Cluster}, and its blueprint builds one, which a module's "
                + $"{TargetKey.Cluster} provider reaches. Name the registered cluster under an alias instead."));
        }

        foreach (var (name, level) in Levels(blueprintVersion))
        {
            var unanswered = version.Slots
                .SelectMany(slot => version.Unanswered(slot, level.Needs, buildsCluster).Select(key => (Key: key, Slot: slot.Name)))
                .GroupBy(pair => pair.Key, pair => pair.Slot)
                .OrderBy(group => group.Key.ToString(), StringComparer.Ordinal);

            foreach (var group in unanswered)
            {
                var slots = group.Distinct().Order(StringComparer.Ordinal).ToList();
                var where = slots.Count == version.Slots.Count
                    ? "nothing here answers for it"
                    : $"slot{(slots.Count == 1 ? "" : "s")} {string.Join(", ", slots.Select(slot => $"'{slot}'"))} "
                      + "reach nothing as it";

                items.Add(Blocked(
                    $"The {name} {level.Needing(group.Key)}, and {where}. Name a target for it on the version, "
                    + "or on each slot."));
            }
        }

        return items;
    }

    private static IEnumerable<(string Name, BlueprintTool Level)> Levels(EnvironmentBlueprintVersion blueprintVersion)
    {
        yield return ("foundation", blueprintVersion.Tool);

        if (blueprintVersion.SlotTool is { } slot)
            yield return ("slot level", slot);
    }

    private static ReadinessItem Blocked(string note) => new(EnvironmentSections.RunsOn, ReadinessStatus.Blocked, note);
}
