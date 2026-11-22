using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

/// <summary>
/// Builds a version's environment contract from the blueprints it names, and checks the version's reads against that
/// contract (ADR014).
/// </summary>
/// <remarks>
/// This lives here rather than on the aggregate because the contract is made of other aggregates. They are the latest
/// runnable version of each environment blueprint the version names. The rule itself — the intersection, and what a
/// read must match — is in the domain's <see cref="EnvironmentContract"/>.
/// </remarks>
internal static class EnvironmentContractResolver
{
    public static async ValueTask<EnvironmentContract> ForAsync(
        IBlueprintReader blueprints,
        BlueprintVersion version,
        CancellationToken ct)
    {
        if (version is EnvironmentBlueprintVersion environment)
            return EnvironmentContract.ForSlotLevel(environment);

        if (version is not WorkloadBlueprintVersion { RunsOn.Count: > 0 } workload)
            return EnvironmentContract.None;

        var runsOn = new List<(string, EnvironmentBlueprintVersion?)>();

        foreach (var id in workload.RunsOn)
        {
            // Gone since it was named: it publishes nothing, which the contract then says.
            var blueprint = await blueprints.GetAsync(id, ct);
            runsOn.Add((blueprint?.Name.ToString() ?? id.ToString(), blueprint?.LatestRunnable as EnvironmentBlueprintVersion));
        }

        return EnvironmentContract.Of(runsOn);
    }

    /// <summary>Checks that every id names an environment blueprint that is not archived.</summary>
    public static async ValueTask EnsureEnvironmentBlueprintsAsync(
        IBlueprintReader blueprints,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        foreach (var id in ids.Distinct())
        {
            var blueprint = await blueprints.GetAsync(id, ct) ?? throw new NotFoundException(BlueprintHandlers.EntityType, id);

            if (blueprint.Type != BlueprintType.Environment)
            {
                throw new OrchestratorDomainException(
                    $"'{blueprint.Name}' is {Article.Before(blueprint.Type)} blueprint. A version runs on environment blueprints.");
            }

            if (blueprint.Status == BlueprintStatus.Archived)
                throw new OrchestratorDomainException($"'{blueprint.Name}' is archived, and nothing new is designed against it.");
        }
    }

    /// <summary>
    /// Refuses the reads among <paramref name="inputs"/> that the contract does not hold. One error names all of them.
    /// </summary>
    public static async ValueTask EnsureReadsFitAsync(
        IBlueprintReader blueprints,
        BlueprintVersion version,
        IEnumerable<InputDefinition> inputs,
        CancellationToken ct)
    {
        var contract = await ForAsync(blueprints, version, ct);

        var problems = inputs.SelectMany(contract.Problems).ToList();

        if (problems.Count == 0)
            return;

        throw new OrchestratorDomainException(
            "Outside the environment contract:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, problems.Select(problem => $"  • {problem}")));
    }
}
