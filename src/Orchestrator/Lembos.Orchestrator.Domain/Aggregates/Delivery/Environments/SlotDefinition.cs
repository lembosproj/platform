using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// One slot an environment offers, declared on an <see cref="EnvironmentVersion"/> and described by labelled
/// <see cref="SlotDimension"/>s such as <c>country=DE</c> or <c>region=eu-west-1</c>.
/// </summary>
/// <remarks>
/// The name is the identity across versions, so a <c>SlotInstance</c> keyed on it survives a republish (ADR005).
/// Whether work may land in the slot is not here: cordoning and draining are actions on the slot's instance, and
/// publish nothing.
/// </remarks>
public sealed class SlotDefinition : ValueObject
{
    /// <summary>Name of the implicit slot a single-slot environment declares.</summary>
    public const string DefaultSlotName = "default";

    private const int MaxNameLength = 63;

    public string Name { get; private set; } = null!;

    private readonly List<string> _dependsOn = [];

    /// <summary>
    /// The slots of its environment that this slot is rolled out after. With none, it goes in the first round. It is
    /// not
    /// part of the build signature, so changing it rebuilds nothing (<see cref="SlotOrder"/>).
    /// </summary>
    public IReadOnlyList<string> DependsOn => _dependsOn.AsReadOnly();

    private readonly List<SlotDimension> _dimensions = [];
    public IReadOnlyList<SlotDimension> Dimensions => _dimensions.AsReadOnly();

    private readonly List<EnvironmentOutput> _outputOverrides = [];

    /// <summary>
    /// Outputs this slot publishes in place of the version's own, such as a payment provider that differs per country.
    /// </summary>
    public IReadOnlyList<EnvironmentOutput> OutputOverrides => _outputOverrides.AsReadOnly();

    private readonly List<EnvironmentTarget> _targets = [];

    /// <summary>
    /// Targets this slot names in place of the version's under the same key, such as another account of the same
    /// provider, or beside them under a key of its own. Empty means the slot inherits the version's targets.
    /// </summary>
    /// <remarks>
    /// Refused unless the version allows cross-target slots. It is allowed at all because otherwise a split like
    /// "German
    /// data in the EU account" would fork the environment, and slots exist so that geography does not fork one.
    /// </remarks>
    public IReadOnlyList<EnvironmentTarget> Targets => _targets.AsReadOnly();

    private readonly List<InputValue> _inputValues = [];

    /// <summary>Values this slot supplies for its environment blueprint's slot level.</summary>
    /// <remarks>
    /// Never for the foundation. Slots that share a foundation would otherwise disagree about one thing. A slot gives
    /// the
    /// foundation only its dimensions, each answering the environment input of its name (ADR005).
    /// </remarks>
    public IReadOnlyList<InputValue> InputValues => _inputValues.AsReadOnly();

    // EF Core
    private SlotDefinition() { }

    public SlotDefinition(
        string name,
        IEnumerable<SlotDimension>? dimensions,
        IEnumerable<EnvironmentOutput>? outputOverrides = null,
        IEnumerable<EnvironmentTarget>? targets = null,
        IEnumerable<InputValue>? inputValues = null,
        IEnumerable<string>? dependsOn = null)
    {
        Name = NormaliseName(name);

        foreach (var before in (dependsOn ?? []).Select(NormaliseName).Distinct(StringComparer.Ordinal))
        {
            if (before == Name)
                throw new OrchestratorDomainException($"Slot '{Name}' cannot depend on itself.");

            _dependsOn.Add(before);
        }

        foreach (var target in (targets ?? []).Where(target => target is not null))
        {
            if (_targets.Any(existing => existing.Key == target.Key))
                throw new OrchestratorDomainException($"Slot '{Name}' already names a target for {target.Key}.");

            _targets.Add(target);
        }

        foreach (var dimension in (dimensions ?? []).Where(dimension => dimension is not null).Distinct())
        {
            // One value per axis. A slot claiming country=DE and country=FR is not one slot,
            // it is two, and every downstream matcher would have to guess which was meant.
            if (_dimensions.Any(existing =>
                    string.Equals(existing.Key, dimension.Key, StringComparison.OrdinalIgnoreCase)))
            {
                throw new OrchestratorDomainException(
                    $"Slot '{Name}' already has a dimension for '{dimension.Key}'.");
            }

            _dimensions.Add(dimension);
        }

        foreach (var output in (outputOverrides ?? []).Where(output => output is not null))
        {
            if (_outputOverrides.Any(existing =>
                    string.Equals(existing.Name, output.Name, StringComparison.Ordinal)))
            {
                throw new OrchestratorDomainException(
                    $"Slot '{Name}' already overrides '{output.Name}'. A name has one value.");
            }

            _outputOverrides.Add(output);
        }

        foreach (var value in (inputValues ?? []).Where(value => value is not null))
        {
            if (_inputValues.Any(existing =>
                    string.Equals(existing.Name, value.Name, StringComparison.Ordinal)))
            {
                throw new OrchestratorDomainException(
                    $"Slot '{Name}' already supplies '{value.Name}' — a property is filled once.");
            }

            _inputValues.Add(value);
        }
    }

    /// <summary>The implicit single slot an environment that is not subdivided declares.</summary>
    public static SlotDefinition Default() => new(DefaultSlotName, null);

    /// <summary>A copy of this slot that is rolled out after <paramref name="dependsOn"/> instead.</summary>
    public SlotDefinition DependingOn(IEnumerable<string> dependsOn) =>
        new(Name, _dimensions, _outputOverrides, _targets, _inputValues, dependsOn);

    /// <summary>How <see cref="SlotOrder"/> reads it.</summary>
    public OrderedSlot ToOrdered() => new(Name, _dependsOn);

    public bool IsDefault => Name == DefaultSlotName && _dimensions.Count == 0;

    public bool Matches(IReadOnlyCollection<SlotDimension> required)
    {
        ArgumentNullException.ThrowIfNull(required);

        return required.All(_dimensions.Contains);
    }

    public override string ToString() =>
        _dimensions.Count == 0
            ? Name
            : $"{Name}[{string.Join(',', _dimensions.Select(dimension => dimension.ToString()))}]";

    /// <summary>Everything about this slot that a version's content hash must cover.</summary>
    /// <remarks>
    /// Separate from <see cref="ToString"/>, which names the slot for a reader. Targets must change the hash, but a
    /// label with targets in it would appear in every log line and error message.
    /// </remarks>
    public string ContentSignature() =>
        string.Join('|',
            [
                ToString(),
                .. _targets.Select(target => target.Signature).Order(StringComparer.Ordinal),
                // What the version decides about the slot's order, so reordering is a different version — but
                // never part of the build signature below, since it rebuilds nothing.
                $"dependsOn={string.Join(',', _dependsOn.Order(StringComparer.Ordinal))}",
                .. _outputOverrides.Select(output => output.ToString()).Order(StringComparer.Ordinal),
                .. _inputValues.Select(value => value.ToString()).Order(StringComparer.Ordinal)
            ]);

    /// <summary>
    /// What this slot's level is built from, given the environment's blueprint version. Null when no blueprint version
    /// is given.
    /// </summary>
    /// <remarks>
    /// Narrower than <see cref="ContentSignature"/> on purpose. Drift means that what was built is not what is asked
    /// for, so only what a build reads belongs here: the name and dimensions, the targets, the blueprint version and
    /// the
    /// slot's values. Output overrides and the slots it depends on build nothing. A new blueprint version rebuilds the
    /// slots as well as the foundation.
    /// </remarks>
    public string? BuildSignature(EntityRef? blueprintVersionRef) =>
        blueprintVersionRef is null
            ? null
            : EnvironmentVersion.Hash(string.Join('|',
                [
                    ToString(),
                    .. _targets.Select(target => target.Signature).Order(StringComparer.Ordinal),
                    blueprintVersionRef.ToString(),
                    .. _inputValues.Select(value => value.ToString()).Order(StringComparer.Ordinal)
                ]));

    /// <summary>
    /// A slot name as it is stored and compared: trimmed and lower-cased, so "EU-North" and "eu-north" name one slot.
    /// </summary>
    public static string NormaliseName(string name)
    {
        var trimmed = name?.Trim().ToLowerInvariant() ?? string.Empty;

        if (trimmed.Length == 0)
            throw new OrchestratorDomainException("Slot name is required.");
        if (trimmed.Length > MaxNameLength)
            throw new OrchestratorDomainException(
                $"Slot name '{name}' is longer than {MaxNameLength} characters.");

        return trimmed;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Name;

        foreach (var dimension in _dimensions.OrderBy(d => d.Key, StringComparer.OrdinalIgnoreCase))
            yield return dimension;
        foreach (var output in _outputOverrides.OrderBy(o => o.Name, StringComparer.Ordinal))
            yield return output;

        foreach (var target in _targets.OrderBy(target => target.Key.ToString(), StringComparer.Ordinal))
            yield return target;

        yield return string.Join(',', _dependsOn.Order(StringComparer.Ordinal));

        foreach (var value in _inputValues.OrderBy(v => v.Name, StringComparer.Ordinal))
            yield return value.ToString();
    }
}
