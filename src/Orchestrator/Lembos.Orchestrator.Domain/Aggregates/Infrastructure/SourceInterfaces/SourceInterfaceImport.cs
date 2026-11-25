using System.Text.Json.Nodes;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;

/// <summary>How a row of the version differs from what the module declares.</summary>
public enum InterfaceChange
{
    /// <summary>The module declares it, and the version does not take it yet.</summary>
    Added = 1,

    /// <summary>Both have it, and its type, required or sensitive flag, default or description differ.</summary>
    Changed = 2,

    /// <summary>The version takes it, and the module no longer declares it.</summary>
    Removed = 3
}

/// <summary>One input or output where the version and the module disagree.</summary>
/// <param name="Observed">What the module declares. Null for a row it no longer declares.</param>
/// <param name="Current">What the version has. Null for a row it does not take yet.</param>
/// <param name="Aspects">
/// For a changed row, what differs, such as <c>type</c>, <c>required</c>, <c>default</c> or <c>description</c>.
/// </param>
public sealed record InputDifference(
    string Name,
    InterfaceChange Change,
    ObservedInput? Observed,
    InputDefinition? Current,
    IReadOnlyList<string>? Aspects = null);

/// <inheritdoc cref="InputDifference"/>
public sealed record OutputDifference(
    string Name,
    InterfaceChange Change,
    ObservedOutput? Observed,
    OutputDefinition? Current,
    IReadOnlyList<string>? Aspects = null);

/// <summary>What an import did to one type of row, by name, so the author can find each change in the table.</summary>
public sealed record ImportChanges(
    IReadOnlyList<string> Added,
    IReadOnlyList<(string Name, IReadOnlyList<string> Aspects)> Changed,
    IReadOnlyList<string> Removed)
{
    /// <summary>How many names one part lists before it counts the rest, because a chart can change hundreds.</summary>
    private const int Listed = 5;

    public bool None => Added.Count + Changed.Count + Removed.Count == 0;

    /// <summary>"added replicas; changed size_class (type), slot (default); removed legacy".</summary>
    public override string ToString() =>
        None
            ? "already matched"
            : string.Join("; ", new[]
            {
                Part("added", Added),
                Part("changed", [.. Changed.Select(change => $"{change.Name} ({string.Join(", ", change.Aspects)})")]),
                Part("removed", Removed)
            }.OfType<string>());

    private static string? Part(string verb, IReadOnlyList<string> names) =>
        names.Count == 0
            ? null
            : $"{verb} {string.Join(", ", names.Take(Listed))}"
              + (names.Count > Listed ? $" and {names.Count - Listed} more" : string.Empty);
}

/// <summary>What an import did, for inputs and for outputs.</summary>
/// <param name="PublishesOutputs">Whether the tool reports outputs at all. A chart never does.</param>
public sealed record ModuleImportResult(
    bool Inputs,
    bool Outputs,
    ImportChanges InputChanges,
    ImportChanges OutputChanges,
    bool PublishesOutputs = true)
{
    /// <summary>One sentence per part for the sheet that asked: "Inputs: added replicas; removed legacy."</summary>
    public string Describe() =>
        string.Join(" ", new[]
        {
            Inputs ? $"Inputs: {InputChanges}." : null,
            Outputs ? PublishesOutputs ? $"Outputs: {OutputChanges}." : "Outputs: the tool reports none of its own." : null
        }.OfType<string>());
}

/// <summary>
/// The difference between what a draft takes at one level and what its module declares, and what an import does.
/// </summary>
/// <remarks>
/// An import takes the rows from the module, and keeps the author's choice of who provides each one (see ADR018). A
/// row's type comes from the module only when the module declares one, and its description only when the author wrote
/// none. The blueprint's limits are kept wherever the new type still takes them.
/// </remarks>
public static class SourceInterfaceImport
{
    public static IReadOnlyList<InputDifference> InputDifferences(BlueprintVersion version, SourceInterface observed)
    {
        var current = version.InputsAt(observed.Level).ToList();

        return
        [
            .. observed.Inputs.OrderBy(input => input.Order).Select(input =>
                current.FirstOrDefault(row => row.Name == input.Name) is { } row
                    ? Differs(input, row) is { Count: > 0 } aspects
                        ? new InputDifference(input.Name, InterfaceChange.Changed, input, row, aspects)
                        : null
                    : new InputDifference(input.Name, InterfaceChange.Added, input, null)).OfType<InputDifference>(),
            .. current.Where(row => observed.FindInput(row.Name) is null)
                .Select(row => new InputDifference(row.Name, InterfaceChange.Removed, null, row))
        ];
    }

    /// <param name="reportedTypes">
    /// By name, the type each output was last reported with by an instance of the blueprint's earlier versions. It is
    /// used when neither the module nor the row gives a type, because an output block declares none.
    /// </param>
    public static IReadOnlyList<OutputDifference> OutputDifferences(
        BlueprintVersion version, SourceInterface observed, IReadOnlyDictionary<string, string>? reportedTypes = null)
    {
        if (!observed.PublishesOutputs)
            return [];

        var current = version.OutputsAt(observed.Level).Where(output => output.Source is OwnOutput).ToList();
        var declaredElsewhere = version.OutputsAt(observed.Level).Where(output => output.Source is not OwnOutput)
            .Select(output => output.Name).ToHashSet(StringComparer.Ordinal);

        return
        [
            .. observed.Outputs.OrderBy(output => output.Order).Where(output => !declaredElsewhere.Contains(output.Name))
                .Select(output => current.FirstOrDefault(row => row.Name == output.Name) is { } row
                    ? Differs(output, row, reportedTypes?.GetValueOrDefault(output.Name)) is { Count: > 0 } aspects
                        ? new OutputDifference(output.Name, InterfaceChange.Changed, output, row, aspects)
                        : null
                    : new OutputDifference(output.Name, InterfaceChange.Added, output, null)).OfType<OutputDifference>(),
            .. current.Where(row => observed.FindOutput(row.Name) is null)
                .Select(row => new OutputDifference(row.Name, InterfaceChange.Removed, null, row))
        ];
    }

    /// <summary>
    /// Makes the level's inputs, outputs or both match what the module declares, through the draft's own rules, and
    /// returns what it did.
    /// </summary>
    /// <param name="reportedTypes">See <see cref="OutputDifferences"/>.</param>
    public static ModuleImportResult Apply(
        Blueprint blueprint,
        Guid versionId,
        SourceInterface observed,
        bool inputs,
        bool outputs,
        Guid? actorId,
        IReadOnlyDictionary<string, string>? reportedTypes = null)
    {
        var version = blueprint.FindVersion(versionId)
                      ?? throw new OrchestratorDomainException($"Version '{versionId}' is not part of '{blueprint.Name}'.");

        if (observed.State != SourceInterfaceState.Read)
        {
            throw new OrchestratorDomainException(observed.State == SourceInterfaceState.Unreadable
                ? $"The module could not be read: {observed.Message}"
                : "The module is still being read. Import once its reading has finished.");
        }

        var source = version.ToolAt(observed.Level)?.Source;

        if (!observed.Describes(source))
        {
            throw new OrchestratorDomainException(
                "What was read is of another source than the one this level now names. Import again to read that one.");
        }

        // Who answers an input nobody has bound yet: an environment blueprint's environment, as the author would choose
        // for it in the editor, and otherwise the spec (ADR014).
        var newcomer = blueprint is EnvironmentBlueprint ? InputProvider.Environment : InputProvider.Spec;
        var inputChanges = inputs ? InputDifferences(version, observed) : [];
        var outputChanges = outputs ? OutputDifferences(version, observed, reportedTypes) : [];
        var removedInputs = new List<string>();

        foreach (var change in inputChanges)
        {
            switch (change)
            {
                case { Change: InterfaceChange.Added, Observed: { } input }:
                    blueprint.AddDraftInput(versionId, observed.Level, Declare(input, current: null, newcomer), actorId);
                    break;

                case { Change: InterfaceChange.Changed, Observed: { } input, Current: { } row }:
                    blueprint.UpdateDraftInput(versionId, observed.Level, row.Name, Declare(input, row, newcomer), actorId);
                    break;

                case { Change: InterfaceChange.Removed, Current: { } row }:
                    removedInputs.Add(row.Name);
                    break;
            }
        }

        // Removed together, so an input another one's default or condition names goes in the same act as that one.
        if (removedInputs.Count > 0)
            blueprint.RemoveDraftInputs(versionId, observed.Level, removedInputs, actorId);

        foreach (var change in outputChanges)
        {
            switch (change)
            {
                case { Change: InterfaceChange.Added, Observed: { } output }:
                    blueprint.AddDraftOutput(
                        versionId, observed.Level, Declare(output, current: null, reportedTypes?.GetValueOrDefault(output.Name)), actorId);
                    break;

                case { Change: InterfaceChange.Changed, Observed: { } output, Current: { } row }:
                    blueprint.UpdateDraftOutput(
                        versionId, observed.Level, row.Name, Declare(output, row, reportedTypes?.GetValueOrDefault(output.Name)), actorId);
                    break;

                case { Change: InterfaceChange.Removed, Current: { } row }:
                    blueprint.RemoveDraftOutput(versionId, observed.Level, row.Name, actorId);
                    break;
            }
        }

        return new ModuleImportResult(
            inputs,
            outputs,
            Summarise(inputChanges.Select(change => (change.Name, change.Change, change.Aspects))),
            Summarise(outputChanges.Select(change => (change.Name, change.Change, change.Aspects))),
            observed.PublishesOutputs);
    }

    private static ImportChanges Summarise(IEnumerable<(string Name, InterfaceChange Change, IReadOnlyList<string>? Aspects)> changes)
    {
        var all = changes.ToList();

        return new ImportChanges(
            [.. all.Where(change => change.Change == InterfaceChange.Added).Select(change => change.Name)],
            [.. all.Where(change => change.Change == InterfaceChange.Changed)
                .Select(change => (change.Name, change.Aspects ?? []))],
            [.. all.Where(change => change.Change == InterfaceChange.Removed).Select(change => change.Name)]);
    }

    // ── What a row comes to ──

    private static InputDeclaration Declare(ObservedInput input, InputDefinition? current, InputProvider newcomer)
    {
        var type = TypeOf(input.TypeSchema, current?.TypeSchema);

        return new InputDeclaration(
            input.Name,
            type,
            input.Required,
            current?.Description ?? input.Description,
            input.DefaultJson,
            current is null ? SuppliedBy(newcomer, type) : Rebind(input.Name, type, current, newcomer),
            // The blueprint's own narrowing, wherever the module's type still has the place and still leaves it room.
            current is null ? null : InputLimits.KeptFor(input.Name, type, current.Limits));
    }

    /// <summary>
    /// The module's type, or the author's when the module declares none, as for a Terraform output or an untyped
    /// variable. A module that says nothing about a type has not said it is <c>any</c>.
    /// </summary>
    private static string? TypeOf(string? observed, string? current) =>
        string.IsNullOrWhiteSpace(observed) ? current : observed;

    /// <summary>
    /// What the author bound, wherever the module's type still has the place, and <paramref name="newcomer"/> for each
    /// member the module newly declares. A member the author left unbound stays unbound, so the author keeps the
    /// module's default.
    /// </summary>
    private static IReadOnlyList<InputBinding> Rebind(string name, string? type, InputDefinition current, InputProvider newcomer)
    {
        var leaves = TypeSchemaLocator.LeafPaths(type, SourceInterface.MaxTypeDepth);
        var before = TypeSchemaLocator.LeafPaths(current.TypeSchema, SourceInterface.MaxTypeDepth);
        var document = TypeSchemaLocator.Wrap(name, type);

        // A whole answer survives only while the input stays what it was — a value or an object of members — since
        // an answer for one would not fit the other.
        var kept = current.Bindings
            .Where(binding => binding.Path.Length == 0
                ? (leaves.Count == 0) == (before.Count == 0)
                : document is null || TypeSchemaLocator.Describes(document, $"{name}.{binding.Path}"))
            .ToList();

        if (kept.Any(binding => binding.Path.Length == 0))
            return kept;

        if (leaves.Count == 0)
            return kept.Count == 0 && before.Count > 0 ? SuppliedBy(newcomer, type) : kept;

        var fresh = leaves.Except(before, StringComparer.Ordinal)
            .Where(leaf => !kept.Any(binding => Overlaps(binding.Path, leaf)))
            .Select(leaf => InputBinding.Supplied(leaf, newcomer));

        return [.. kept, .. fresh];
    }

    private static bool Overlaps(string left, string right) =>
        left == right
        || left.StartsWith($"{right}.", StringComparison.Ordinal)
        || right.StartsWith($"{left}.", StringComparison.Ordinal);

    /// <param name="reported">The type an instance last reported, used when the module and the row give none.</param>
    private static OutputDeclaration Declare(ObservedOutput output, OutputDefinition? current, string? reported) =>
        new(output.Name, TypeOf(output.TypeSchema, current?.TypeSchema ?? reported), current?.Description ?? output.Description,
            new OwnOutput(output.Sensitive));

    /// <summary>
    /// Supplied by <paramref name="provider"/>, member by member for an object that names its members, as the editor
    /// starts an input.
    /// </summary>
    private static IReadOnlyList<InputBinding> SuppliedBy(InputProvider provider, string? typeSchema) =>
        TypeSchemaLocator.LeafPaths(typeSchema, SourceInterface.MaxTypeDepth) is { Count: > 0 } leaves
            ? [.. leaves.Select(path => InputBinding.Supplied(path, provider))]
            : [InputBinding.Supplied(string.Empty, provider)];

    // ── What counts as a change ──

    /// <summary>What an import would change on a kept input. An empty list means nothing.</summary>
    private static IReadOnlyList<string> Differs(ObservedInput observed, InputDefinition row) =>
    [
        .. Aspect("type", !SameJson(TypeOf(observed.TypeSchema, row.TypeSchema), row.TypeSchema)),
        .. Aspect("required", observed.Required != row.Required),
        .. Aspect("default", !SameJson(observed.DefaultJson, row.DeclaredDefault)),
        .. Aspect("description", row.Description is null && observed.Description is not null)
    ];

    private static IReadOnlyList<string> Differs(ObservedOutput observed, OutputDefinition row, string? reported) =>
    [
        .. Aspect("type", !SameJson(TypeOf(observed.TypeSchema, row.TypeSchema ?? reported), row.TypeSchema)),
        .. Aspect("sensitive", observed.Sensitive != row.Sensitive),
        .. Aspect("description", row.Description is null && observed.Description is not null)
    ];

    private static IEnumerable<string> Aspect(string name, bool differs) => differs ? [name] : [];

    /// <summary>The same JSON value, whatever its spacing or the order of an object's members.</summary>
    private static bool SameJson(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return string.IsNullOrWhiteSpace(left) == string.IsNullOrWhiteSpace(right);

        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(left), JsonNode.Parse(right));
        }
        catch (System.Text.Json.JsonException)
        {
            return string.Equals(left.Trim(), right.Trim(), StringComparison.Ordinal);
        }
    }
}
