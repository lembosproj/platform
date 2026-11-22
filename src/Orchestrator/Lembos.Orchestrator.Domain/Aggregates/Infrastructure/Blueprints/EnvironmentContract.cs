using Lembos.Core.Infrastructure;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>One name a contract holds, with its type where every environment blueprint agrees on one.</summary>
public sealed record ContractOutput(string Name, string? TypeSchema, string? Description);

/// <summary>
/// What a blueprint version may read as <c>environment.outputs.*</c> and <c>environment.slot.dimensions.*</c>
/// (ADR014). For a component or a resource, it is the outputs that every environment blueprint it runs on publishes at
/// its latest runnable version, and the dimensions each requires of every slot. For an environment blueprint's slot
/// level, it is what its own foundation publishes and the dimensions its own version requires.
/// </summary>
/// <remarks>
/// The intersection, because a name that only one environment blueprint promises would resolve in some environments
/// and not in others. Placement, not this contract, is the final check: it compares against the blueprint version an
/// environment is actually built from.
/// </remarks>
public sealed class EnvironmentContract
{
    private readonly IReadOnlyList<string> _unpublished;
    private readonly Source _source;

    private EnvironmentContract(
        IReadOnlyList<ContractOutput> outputs,
        IReadOnlyList<DimensionDefinition> dimensions,
        IReadOnlyList<string> unpublished,
        Source source)
    {
        Outputs = outputs;
        Dimensions = dimensions;
        _unpublished = unpublished;
        _source = source;
    }

    /// <summary>Nothing may be read: the version names no environment blueprint it runs on.</summary>
    public static EnvironmentContract None { get; } = new([], [], [], Source.Nothing);

    public IReadOnlyList<ContractOutput> Outputs { get; }

    public IReadOnlyList<DimensionDefinition> Dimensions { get; }

    /// <summary>
    /// What an environment blueprint version's slot level may read: what its own foundation publishes, because each
    /// slot is built on it, and the dimensions it requires of every slot.
    /// </summary>
    public static EnvironmentContract ForSlotLevel(EnvironmentBlueprintVersion version) =>
        new([.. version.OutputsAt(EnvironmentLevel.Foundation)
                .OrderBy(output => output.Name, StringComparer.Ordinal)
                .Select(output => new ContractOutput(output.Name, output.TypeSchema, output.Description))],
            [.. version.Dimensions.OrderBy(dimension => dimension.Name, StringComparer.Ordinal)],
            [],
            Source.Foundation);

    /// <summary>
    /// The contract of the environment blueprints a version runs on, each with its latest runnable version. The version
    /// is null for a blueprint that has none yet, which then publishes nothing to read.
    /// </summary>
    public static EnvironmentContract Of(IReadOnlyList<(string BlueprintName, EnvironmentBlueprintVersion? Version)> blueprints)
    {
        if (blueprints.Count == 0)
            return None;

        var unpublished = blueprints
            .Where(blueprint => blueprint.Version is null)
            .Select(blueprint => blueprint.BlueprintName)
            .ToList();

        var published = blueprints
            .Select(blueprint => blueprint.Version?.PublishedOutputs ?? [])
            .ToList();

        var outputs = published[0]
            .Where(output => published.All(each => each.Any(other => other.Name == output.Name)))
            .Select(output =>
            {
                var types = published
                    .Select(each => each.First(other => other.Name == output.Name).TypeSchema)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                return new ContractOutput(output.Name, types.Count == 1 ? types[0] : null, output.Description);
            })
            .ToList();

        var required = blueprints
            .Select(blueprint => blueprint.Version?.Dimensions ?? [])
            .ToList();

        var dimensions = required[0]
            .Where(dimension => required.All(each => each.Any(other => other.Name == dimension.Name)))
            .OrderBy(dimension => dimension.Name, StringComparer.Ordinal)
            .ToList();

        return new EnvironmentContract(outputs, dimensions, unpublished, Source.RunsOn);
    }

    public bool Publishes(string name) =>
        Outputs.Any(output => string.Equals(output.Name, name, StringComparison.Ordinal));

    public bool Requires(string dimension) =>
        Dimensions.Any(each => string.Equals(each.Name, dimension, StringComparison.Ordinal));

    /// <summary>
    /// Why each of an input's <c>environment.outputs.*</c> and <c>environment.slot.dimensions.*</c> reads is not in
    /// the contract; empty when all are.
    /// </summary>
    public IReadOnlyList<string> Problems(InputDefinition input)
    {
        if (input.Value is not { } value)
            return [];

        var problems = new List<string>();
        var document = TypeSchemaLocator.Wrap(input.Name, input.TypeSchema);

        foreach (var (path, reference) in value.ReferencesByPath())
        {
            if (ValueVocabulary.SlotDimensionKey(reference) is { } dimension && !Requires(dimension))
            {
                var at = path.Length == 0 ? input.Name : $"{input.Name}.{path}";
                problems.Add($"'{at}' reads {reference}, which {NotRequired()}");
            }
        }

        foreach (var (path, reference) in value.ReferencesByPath()
                     .Where(read => read.Reference is EnvironmentOutputReference)
                     .Select(read => (read.Path, Reference: (EnvironmentOutputReference)read.Reference)))
        {
            var at = path.Length == 0 ? input.Name : $"{input.Name}.{path}";

            if (Outputs.FirstOrDefault(output => output.Name == reference.Name) is not { } output)
            {
                problems.Add($"'{at}' reads {reference}, which {NotPublished()}");
                continue;
            }

            // Only a whole value read as it is: a template's hole is interpolated into a string, whatever it holds.
            if (value.At(path) is DeclaredValue.Leaf { Expression: ReferenceExpression }
                && TypeSchemaLocator.TypesAt(document, at) is { } expected
                && TypeSchemaLocator.TypesOf(output.TypeSchema) is { } offered
                && !TypeSchemaLocator.Overlap(expected, offered))
            {
                problems.Add(
                    $"'{at}' is {string.Join(" or ", expected.Order())}, and {reference} is "
                    + $"{string.Join(" or ", offered.Order())}.");
            }
        }

        return problems;
    }

    /// <summary>Every problem across a version's inputs, at every level.</summary>
    public IReadOnlyList<string> Problems(BlueprintVersion version) =>
        [.. version.Levels.SelectMany(version.InputsAt).SelectMany(Problems)];

    private string NotRequired() => _source switch
    {
        Source.Nothing =>
            "the version cannot read: it names no environment blueprint it runs on, and a slot's dimensions are "
            + "read only through the ones that require them. Name what it runs on.",
        Source.Foundation when Dimensions.Count == 0 => "this version does not require of its slots. It requires none.",
        Source.Foundation =>
            "this version does not require of its slots. It requires: "
            + string.Join(", ", Dimensions.Select(dimension => dimension.Name)) + ".",
        _ when _unpublished.Count > 0 =>
            $"cannot be read yet: {string.Join(", ", _unpublished.Select(name => $"'{name}'"))} "
            + $"{(_unpublished.Count == 1 ? "has" : "have")} no runnable version, so requires nothing of a slot.",
        _ when Dimensions.Count == 0 =>
            "the environment blueprints it runs on do not all require of their slots. They require none in common.",
        _ =>
            "the environment blueprints it runs on do not all require of their slots. They have in common: "
            + string.Join(", ", Dimensions.Select(dimension => dimension.Name)) + "."
    };

    private string NotPublished() => _source switch
    {
        Source.Nothing =>
            "the version cannot read: it names no environment blueprint it runs on, and an environment's outputs "
            + "are read only through the ones that promise them. Name what it runs on.",
        Source.Foundation when Outputs.Count == 0 => "the foundation does not publish. It publishes nothing.",
        Source.Foundation =>
            "the foundation does not publish. It publishes: "
            + string.Join(", ", Outputs.Select(output => output.Name)) + ".",
        _ when _unpublished.Count > 0 =>
            $"cannot be read yet: {string.Join(", ", _unpublished.Select(name => $"'{name}'"))} "
            + $"{(_unpublished.Count == 1 ? "has" : "have")} no runnable version, so publishes nothing to read.",
        _ when Outputs.Count == 0 =>
            "the environment blueprints it runs on do not all publish. They publish no name in common.",
        _ =>
            "the environment blueprints it runs on do not all publish. They have in common: "
            + string.Join(", ", Outputs.Select(output => output.Name)) + "."
    };

    private enum Source
    {
        RunsOn,
        Nothing,
        Foundation
    }
}
