using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery;

/// <summary>
/// What each entry that a subject depends on publishes where the subject runs. A spec's <c>from:</c> reference reads
/// it.
/// </summary>
/// <remarks>
/// <b>Read from the instance the reference binds to</b> (<see cref="DependencyBindingResolver"/>, ADR014). When the
/// binding is ambiguous, nothing is read and the reference comes back unresolved.
/// <para>
/// Only the subject's declared <c>DependsOn</c> edges are read. These are the same edges that a spec version's
/// references are checked against when it publishes. Outputs come only from the current deployment on the dependency's
/// instance, so a torn-down dependency publishes nothing. An output that its tool marked sensitive is left out. A
/// reference copies what it reads into the consumer's recorded inputs, and a sensitive value must not be stored there
/// (ADR014, secrets by reference).
/// </para>
/// </remarks>
internal static class DependencyOutputReader
{
    internal static async ValueTask<IReadOnlyDictionary<EntityRef, IReadOnlyDictionary<string, string>>> ForAsync(
        EntityRef subjectRef,
        Guid environmentId,
        string slotName,
        IComponentReader components,
        IResourceReader resources,
        IWorkloadInstanceReader workloadInstances,
        CancellationToken ct)
    {
        var dependsOn = subjectRef.Type switch
        {
            CatalogEntityTypes.Component => (await components.GetAsync(subjectRef.Id, ct))?.DependsOn,
            CatalogEntityTypes.Resource => (await resources.GetAsync(subjectRef.Id, ct))?.Dependencies
                .Where(dependency => dependency.Type == CatalogDependencyType.DependsOn),
            _ => null
        };

        var outputs = new Dictionary<EntityRef, IReadOnlyDictionary<string, string>>();

        foreach (var target in (dependsOn ?? []).Select(dependency => dependency.Target).Distinct())
        {
            var binding = await DependencyBindingResolver.ForAsync(target, environmentId, slotName, workloadInstances, ct);

            if (Published(binding.Instance?.Deployment) is { Count: > 0 } published)
                outputs[target] = published;
        }

        return outputs;
    }

    private static IReadOnlyDictionary<string, string>? Published(Deployment? deployment)
    {
        if (deployment?.Outputs is not { Length: > 0 } json)
            return null;

        JsonObject? values;

        try
        {
            values = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }

        var sensitive = (deployment.SensitiveOutputNames ?? []).ToHashSet(StringComparer.Ordinal);

        return values?
            .Where(output => output.Value is not null && !sensitive.Contains(output.Key))
            .ToDictionary(output => output.Key, output => output.Value!.ToJsonString(), StringComparer.Ordinal);
    }
}
