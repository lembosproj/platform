using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// Whether a component or resource blueprint version may land in an environment. The environment is built from an
/// environment blueprint the version names. Every <c>environment.outputs.*</c> name the version reads is answered
/// there, and every <c>environment.slot.dimensions.*</c> key it reads is required of each slot (ADR014). Each slot it
/// occupies answers every key its level needs (ADR011).
/// </summary>
/// <remarks>
/// Writing a blueprint version checks its reads against the latest runnable version of each environment blueprint it
/// names. This check is the one that decides: it uses the blueprint version the environment is built from, which is
/// what a deploy reads.
/// </remarks>
public static class EnvironmentFit
{
    /// <summary>A placed version, and the environment it is checked against.</summary>
    /// <param name="BlueprintVersion">
    /// The environment blueprint version the environment is built from, with its blueprint's id and name.
    /// </param>
    /// <param name="SlotNames">The slots it occupies. A slot's own declared outputs answer only for that slot.</param>
    public sealed record Placement(
        string ReaderName,
        WorkloadBlueprintVersion Reader,
        string EnvironmentName,
        EnvironmentVersion Environment,
        (Guid BlueprintId, string Name, EnvironmentBlueprintVersion Version)? BlueprintVersion,
        IReadOnlyCollection<string> SlotNames);

    public static IReadOnlyList<string> Problems(Placement placement) =>
        [.. UnansweredKeys(placement), .. ContractProblems(placement)];

    /// <summary>
    /// Each key the version's level needs that a slot it occupies does not answer. A deploy is the gate that decides,
    /// but
    /// this reports the key at placement, so an author learns it where it is written.
    /// </summary>
    private static IEnumerable<string> UnansweredKeys(Placement placement)
    {
        var level = placement.Reader.Tool;
        var buildsCluster = placement.BlueprintVersion?.Version.Generates(ExecutionTargetType.KubernetesCluster) ?? false;

        var unanswered = placement.Environment.Slots
            .Where(slot => placement.SlotNames.Count == 0 || placement.SlotNames.Contains(slot.Name))
            .SelectMany(slot => placement.Environment.Unanswered(slot, level.Needs, buildsCluster)
                .Select(key => (Key: key, Slot: slot.Name)))
            .GroupBy(pair => pair.Key, pair => pair.Slot)
            .OrderBy(group => group.Key.ToString(), StringComparer.Ordinal);

        foreach (var group in unanswered)
        {
            var slots = group.Order(StringComparer.Ordinal).ToList();

            yield return $"{placement.ReaderName} {level.Needing(group.Key)}, and slot{(slots.Count == 1 ? "" : "s")} "
                         + $"{string.Join(", ", slots.Select(slot => $"'{slot}'"))} of '{placement.EnvironmentName}' "
                         + "reach nothing as it. The environment names a target for it, or this version does not land there.";
        }
    }

    private static IReadOnlyList<string> ContractProblems(Placement placement)
    {
        var reader = placement.Reader;

        if (reader.RunsOn.Count == 0)
            return [];

        if (placement.BlueprintVersion is not { } blueprintVersion)
        {
            return
            [
                $"{placement.ReaderName} runs only on the environment blueprints it names, and "
                + $"'{placement.EnvironmentName}' is built from none."
            ];
        }

        if (!reader.RunsOn.Contains(blueprintVersion.BlueprintId))
        {
            return
            [
                $"'{placement.EnvironmentName}' is built from '{blueprintVersion.Name}', which {placement.ReaderName} does "
                + "not name among the environment blueprints it runs on."
            ];
        }

        var published = blueprintVersion.Version.PublishedOutputs.Select(output => output.Name).ToHashSet(StringComparer.Ordinal);

        var missing = reader.EnvironmentOutputNames()
            .Where(name => !published.Contains(name) && blueprintVersion.Version.FallbackFor(name) is null)
            .Where(name => placement.SlotNames.Count == 0
                ? placement.Environment.FindOutput(name) is null
                : placement.SlotNames.Any(slot => placement.Environment.FindOutput(name, slot) is null))
            .ToList();

        // Required by the blueprint version is enough: publishing the environment version held every slot to it.
        var unrequired = reader.SlotDimensionNames()
            .Where(name => !blueprintVersion.Version.Dimensions.Any(dimension => dimension.Name == name))
            .ToList();

        return
        [
            .. missing.Count == 0
                ? []
                : new[]
                {
                    $"{placement.ReaderName} reads {string.Join(", ", missing.Select(name => $"environment.outputs.{name}"))}, "
                    + $"which '{placement.EnvironmentName}' does not publish: not an output of "
                    + $"'{blueprintVersion.Name}@{blueprintVersion.Version.VersionTag}', not declared by the environment, and covered "
                    + "by no fallback."
                },
            .. unrequired.Count == 0
                ? []
                : new[]
                {
                    $"{placement.ReaderName} reads "
                    + $"{string.Join(", ", unrequired.Select(name => $"environment.slot.dimensions.{name}"))}, which "
                    + $"'{blueprintVersion.Name}@{blueprintVersion.Version.VersionTag}' does not require of the slots of "
                    + $"'{placement.EnvironmentName}'."
                }
        ];
    }
}
