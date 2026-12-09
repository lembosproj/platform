using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

/// <summary>One connection field of a generated target, and the reference it is read from.</summary>
/// <param name="Reference">
/// As an author writes it: <c>environment.outputs.cluster_endpoint</c>, <c>outputs.namespace</c>,
/// <c>environment.slot.dimensions.region</c>.
/// </param>
public sealed record TargetConnectionFieldDto(string Field, string Reference);

/// <param name="Method">
/// A method that exchanges its parent's credential, such as <c>EKS_IAM_TOKEN_EXCHANGE</c>.
/// </param>
public sealed record TargetGenerationDto(
    [property: AcceptedValues(typeof(EnvironmentLevel))] string Level,
    [property: AcceptedValues(typeof(ExecutionTargetType))] string Type,
    [property: AcceptedValues(typeof(CredentialMethod))] string Method,
    IReadOnlyList<TargetConnectionFieldDto> Connection);

public static class BlueprintCompositions
{
    internal static TargetGeneration ToGeneration(TargetGenerationDto dto) =>
        new(RequestMapping.ToEnum<EnvironmentLevel>(dto.Level, "target generation level"),
            RequestMapping.ToEnum<ExecutionTargetType>(dto.Type, "execution target type"),
            RequestMapping.ToEnum<CredentialMethod>(dto.Method, "credential method"),
            dto.Connection.ToDictionary(
                field => field.Field.Trim(),
                field => ValueVocabulary.TryResolveConnectionReference(field.Reference, out var reference, out var error)
                    ? reference
                    : throw new OrchestratorDomainException($"'{field.Field}' reads '{field.Reference}', which {error}."),
                StringComparer.Ordinal));

    public static TargetGenerationDto ToDto(TargetGeneration generation) =>
        new(generation.Level.ToString(),
            generation.Type.ToString(),
            generation.Method.ToString(),
            [.. generation.Connection.Select(entry => new TargetConnectionFieldDto(entry.Key, entry.Value.ToString()))]);

    /// <summary>
    /// Finds each output a generation reads that the level it reads from does not declare, and each slot dimension it
    /// reads that the version does not require.
    /// </summary>
    /// <remarks>
    /// This is checked at publish. That is the one moment when the outputs are final and nothing depends on the mapping
    /// yet. A mapping that reads outputs a level never produces would silently produce nothing the first time a slot
    /// was built. <c>outputs.*</c> reads the generating level's own outputs. That level is the foundation, or the slot
    /// level for a slot-level target when the version has one. <c>environment.outputs.*</c> reads the foundation's
    /// outputs. <c>environment.slot.dimensions.*</c> reads the dimensions the version requires of every slot.
    /// </remarks>
    internal static IEnumerable<string> PublishProblems(EnvironmentBlueprintVersion version)
    {
        var environmentOutputs = Declared(version, EnvironmentLevel.Foundation);

        foreach (var generation in version.GeneratesTargets)
        {
            var ownOutputs = generation.Level == EnvironmentLevel.Slot && version.HasSlotLevel
                ? Declared(version, EnvironmentLevel.Slot)
                : environmentOutputs;

            var undeclared = generation.OwnOutputNames
                .Where(name => !ownOutputs.Contains(name))
                .Select(name => $"outputs.{name}")
                .Concat(generation.EnvironmentOutputNames
                    .Where(name => !environmentOutputs.Contains(name))
                    .Select(name => $"environment.outputs.{name}"))
                .ToList();

            if (undeclared.Count > 0)
            {
                yield return $"The {generation.Type} target reads {string.Join(", ", undeclared)}, which "
                             + $"{(undeclared.Count == 1 ? "is" : "are")} not declared as an output of the level it "
                             + "reads from. A target is read from what a level says it produces.";
            }

            var unrequired = generation.SlotDimensionNames
                .Where(name => !version.Dimensions.Any(dimension => dimension.Name == name))
                .Select(name => $"environment.slot.dimensions.{name}")
                .ToList();

            if (unrequired.Count > 0)
            {
                yield return $"The {generation.Type} target reads {string.Join(", ", unrequired)}, which the version "
                             + "does not require of every slot. Require it, and every environment built from the version "
                             + "names it.";
            }
        }
    }

    private static HashSet<string> Declared(BlueprintVersion version, EnvironmentLevel level) =>
        version.OutputsAt(level).Select(output => output.Name).ToHashSet(StringComparer.Ordinal);
}
