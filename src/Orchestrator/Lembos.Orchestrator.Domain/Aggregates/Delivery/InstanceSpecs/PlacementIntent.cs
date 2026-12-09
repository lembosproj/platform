using Lembos.Core;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// One environment a spec version wants, and exactly which of its slots.
/// </summary>
/// <remarks>
/// <b>Concrete slots only</b>, by name: never a stage, an environment type or a selector. A selector is evaluated
/// against what exists when it resolves, so a published version would come to mean more as the estate grew, with no
/// new version and no diff. A new slot joins a version only through a new version.
/// </remarks>
public sealed class PlacementIntentEntry : ValueObject
{
    public EntityRef EnvironmentRef { get; private set; } = null!;

    private readonly List<string> _slotNames = [];

    /// <summary>
    /// The slots occupied, one instance each, normalised. Their order means nothing: a release deploys them in
    /// <see cref="SlotRounds"/>, or in the environment's order.
    /// </summary>
    public IReadOnlyList<string> SlotNames => _slotNames.AsReadOnly();

    private List<List<string>>? _slotRounds;

    /// <summary>
    /// The order a release deploys to the slots, as rounds of slots deployed together. Null means the environment's own
    /// order at the time the release is made (see ADR015).
    /// </summary>
    public IReadOnlyList<IReadOnlyList<string>>? SlotRounds =>
        _slotRounds?.Select(round => (IReadOnlyList<string>)round.AsReadOnly()).ToList();

    private readonly List<InputValue> _inputOverrides = [];

    /// <summary>
    /// The environment's layer: values that lie over the version's own in this environment, by
    /// <see cref="EnvironmentRules"/>.
    /// </summary>
    public IReadOnlyList<InputValue> InputOverrides => _inputOverrides.AsReadOnly();

    /// <summary>
    /// Whether the environment has a layer of its own inputs. It is kept apart from the values, so a layer an author
    /// adds stays until they remove it, even while it sets nothing.
    /// </summary>
    public bool HasEnvironmentLayer { get; private set; }

    private readonly SortedDictionary<string, List<InputValue>> _slotOverrides = new(StringComparer.Ordinal);

    /// <summary>
    /// Each slot's layer: values that lie over the environment's layer in one slot the entry occupies. A slot named
    /// here has a layer, even while it sets nothing.
    /// </summary>
    /// <remarks>
    /// Kept on the entry, not on the environment: the slot is the environment's, but what a component reads there is
    /// this spec's to say.
    /// </remarks>
    public IReadOnlyDictionary<string, IReadOnlyList<InputValue>> SlotOverrides =>
        _slotOverrides.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<InputValue>)pair.Value.AsReadOnly(), StringComparer.Ordinal);

    private readonly List<InputMergeRule> _environmentRules = [];

    /// <summary>
    /// How the environment's layer lies over Common, input by input — see <see cref="InputMergeRule"/>.
    /// </summary>
    public IReadOnlyList<InputMergeRule> EnvironmentRules => _environmentRules.AsReadOnly();

    private readonly SortedDictionary<string, List<InputMergeRule>> _slotRules = new(StringComparer.Ordinal);

    /// <summary>How each slot's layer lies over its environment's, input by input.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<InputMergeRule>> SlotRules =>
        _slotRules.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<InputMergeRule>)pair.Value.AsReadOnly(), StringComparer.Ordinal);

    public IReadOnlyList<InputMergeRule> RulesFor(string slotName) =>
        _slotRules.TryGetValue(SlotDefinition.NormaliseName(slotName), out var rules) ? rules.AsReadOnly() : [];

    public IReadOnlyList<InputValue> OverridesFor(string slotName) =>
        _slotOverrides.TryGetValue(SlotDefinition.NormaliseName(slotName), out var values) ? values.AsReadOnly() : [];

    // EF Core
    private PlacementIntentEntry() { }

    public PlacementIntentEntry(
        EntityRef environmentRef,
        IEnumerable<string> slotNames,
        IEnumerable<InputValue>? inputOverrides = null,
        IReadOnlyDictionary<string, IReadOnlyList<InputValue>>? slotOverrides = null,
        bool hasEnvironmentLayer = false,
        IEnumerable<InputMergeRule>? environmentRules = null,
        IReadOnlyDictionary<string, IReadOnlyList<InputMergeRule>>? slotRules = null,
        IEnumerable<IEnumerable<string>>? slotRounds = null)
    {
        if (environmentRef is null)
            throw new OrchestratorDomainException("A placement intent entry must name an environment.");
        if (environmentRef.Type != DeliveryEntityTypes.Environment)
        {
            throw new OrchestratorDomainException(
                $"A placement intent entry names an environment, not {Article.Before(environmentRef.Type)}.");
        }

        ArgumentNullException.ThrowIfNull(slotNames);

        EnvironmentRef = environmentRef;

        // Normalised the way a slot name is everywhere else, so "EU-North" and "eu-north" are one slot
        // rather than two instances of the same workload in one place.
        _slotNames.AddRange(slotNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(SlotDefinition.NormaliseName)
            .Distinct(StringComparer.Ordinal));

        if (_slotNames.Count == 0)
        {
            throw new OrchestratorDomainException(
                $"The entry for {environmentRef} names no slot. Name the slots it occupies, or leave the "
                + "environment out of the intent.");
        }

        foreach (var value in (inputOverrides ?? []).Where(value => value is not null))
        {
            // Twice in one entry is ambiguous in the way it is on the version itself: the second is
            // either a correction the author forgot to make in place or a mistake, and nothing here can
            // tell which. Overriding a value the version also sets is not a duplicate — it is the point.
            if (_inputOverrides.Any(existing =>
                    string.Equals(existing.Name, value.Name, StringComparison.Ordinal)))
            {
                throw new OrchestratorDomainException(
                    $"Duplicate override '{value.Name}' for {environmentRef} — a property is filled once "
                    + "per environment.");
            }

            _inputOverrides.Add(value);
        }

        foreach (var (slot, values) in slotOverrides ?? new Dictionary<string, IReadOnlyList<InputValue>>())
        {
            var name = SlotDefinition.NormaliseName(slot);

            if (!_slotNames.Contains(name, StringComparer.Ordinal))
            {
                throw new OrchestratorDomainException(
                    $"Overrides for slot '{name}' of {environmentRef}, which this version does not run in: they would "
                    + "never be read. Place it there first.");
            }

            var kept = new List<InputValue>();

            foreach (var value in values.Where(value => value is not null))
            {
                if (kept.Any(existing => string.Equals(existing.Name, value.Name, StringComparison.Ordinal)))
                {
                    throw new OrchestratorDomainException(
                        $"Duplicate override '{value.Name}' for slot '{name}' of {environmentRef} — a property is filled "
                        + "once per slot.");
                }

                kept.Add(value);
            }

            _slotOverrides[name] = kept;
        }

        _environmentRules.AddRange(OnePerInput(environmentRules, environmentRef.ToString()));

        foreach (var (slot, rules) in slotRules ?? new Dictionary<string, IReadOnlyList<InputMergeRule>>())
        {
            var name = SlotDefinition.NormaliseName(slot);

            if (!_slotNames.Contains(name, StringComparer.Ordinal))
            {
                throw new OrchestratorDomainException(
                    $"Merge rules for slot '{name}' of {environmentRef}, which this version does not run in: they would "
                    + "never be read. Place it there first.");
            }

            var kept = OnePerInput(rules, $"{environmentRef}/{name}");

            if (kept.Count == 0)
                continue;

            // A rule is said in a layer, so a slot given one has a layer even while it sets no value.
            _slotRules[name] = kept;
            _slotOverrides.TryAdd(name, []);
        }

        HasEnvironmentLayer = hasEnvironmentLayer || _inputOverrides.Count > 0 || _environmentRules.Count > 0;

        if (slotRounds is not null)
        {
            _slotRounds =
            [
                .. SlotOrder.Fit(
                        slotRounds.Select(round => (round ?? []).Where(name => !string.IsNullOrWhiteSpace(name))
                            .Select(SlotDefinition.NormaliseName)),
                        _slotNames)
                    .Select(round => round.ToList())
            ];
        }
    }

    /// <summary>
    /// A layer's rules, one per input: two for one input would be two answers to how it lies over the layer above.
    /// </summary>
    private static List<InputMergeRule> OnePerInput(IEnumerable<InputMergeRule>? rules, string layer)
    {
        var kept = new List<InputMergeRule>();

        foreach (var rule in (rules ?? []).Where(rule => rule is not null))
        {
            if (kept.Any(existing => existing.InputName == rule.InputName))
                throw new OrchestratorDomainException($"Two merge rules for '{rule.InputName}' in {layer} — an input lies over the layer above one way.");

            kept.Add(rule);
        }

        return kept;
    }

    public IEnumerable<SlotReference> Slots => _slotNames.Select(name => new SlotReference(EnvironmentRef, name));

    public bool Occupies(string slotName) =>
        _slotNames.Contains(SlotDefinition.NormaliseName(slotName), StringComparer.Ordinal);

    public override string ToString() =>
        $"{EnvironmentRef} [{string.Join(", ", _slotNames.Order(StringComparer.Ordinal))}]"
        + (_inputOverrides.Count == 0
            ? string.Empty
            : $" {{{string.Join(", ", _inputOverrides.Select(value => value.ToString()).Order(StringComparer.Ordinal))}}}")
        + (HasEnvironmentLayer && _inputOverrides.Count == 0 ? " {}" : string.Empty)
        + string.Concat(_slotOverrides.Select(pair =>
            $" {pair.Key}{{{string.Join(", ", pair.Value.Select(value => value.ToString()).Order(StringComparer.Ordinal))}}}"))
        + (_environmentRules.Count == 0 ? string.Empty : $" rules({string.Join(", ", _environmentRules)})")
        + string.Concat(_slotRules.Select(pair => $" {pair.Key}:rules({string.Join(", ", pair.Value)})"))
        + (_slotRounds is null ? string.Empty : $" rounds({RoundsText})");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return EnvironmentRef;

        foreach (var name in _slotNames.Order(StringComparer.Ordinal))
            yield return name;

        foreach (var value in _inputOverrides.OrderBy(value => value.Name, StringComparer.Ordinal))
            yield return value;

        yield return HasEnvironmentLayer;

        foreach (var (slot, values) in _slotOverrides)
        {
            yield return slot;

            foreach (var value in values.OrderBy(value => value.Name, StringComparer.Ordinal))
                yield return value;
        }

        foreach (var rule in _environmentRules.OrderBy(rule => rule.InputName, StringComparer.Ordinal))
            yield return rule;

        foreach (var (slot, rules) in _slotRules)
        {
            yield return slot;

            foreach (var rule in rules.OrderBy(rule => rule.InputName, StringComparer.Ordinal))
                yield return rule;
        }

        yield return _slotRounds is null ? null : RoundsText;
    }

    // The rounds in sequence, each round's slots in name order: two slots deployed together are the same order whichever
    // is written first, and so the same content hash.
    private string RoundsText =>
        string.Join(" > ", (_slotRounds ?? []).Select(round => string.Join(" ", round.Order(StringComparer.Ordinal))));
}

/// <summary>
/// Where a spec version wants to run: the developer's half of placement. Naming a slot is a request, and a
/// <c>PlacementRule</c> decides whether it is granted (see ADR005, ADR006).
/// </summary>
/// <remarks>
/// A version with no intent wants nothing in particular, and a person decides where it is placed. That is why a
/// version's intent is nullable rather than "everywhere" by default.
/// </remarks>
public sealed class PlacementIntent : ValueObject
{
    private readonly List<PlacementIntentEntry> _entries = [];

    /// <summary>The environments wanted, in the order they were written.</summary>
    public IReadOnlyList<PlacementIntentEntry> Entries => _entries.AsReadOnly();

    // EF Core
    private PlacementIntent() { }

    public PlacementIntent(IEnumerable<PlacementIntentEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _entries.AddRange(entries);

        if (_entries.Count == 0)
        {
            throw new OrchestratorDomainException(
                "A placement intent needs at least one environment. A version that wants nowhere " +
                "records no intent at all rather than an empty one.");
        }

        // Two entries for one environment would give its slots two lists and two sets of overrides with
        // nothing to choose between them. One entry names every slot it wants there.
        var duplicate = _entries
            .GroupBy(entry => entry.EnvironmentRef)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicate is not null)
        {
            throw new OrchestratorDomainException(
                $"Environment '{duplicate.Key}' is named twice in one placement intent. Name it once, "
                + "with every slot it occupies.");
        }
    }

    public static PlacementIntent Of(params PlacementIntentEntry[] entries) => new(entries);

    public PlacementIntentEntry? EntryFor(EntityRef environmentRef) =>
        _entries.FirstOrDefault(entry => entry.EnvironmentRef == environmentRef);

    public IEnumerable<SlotReference> Slots => _entries.SelectMany(entry => entry.Slots);

    public override string ToString() => string.Join("; ", _entries.Select(entry => entry.ToString()));

    protected override IEnumerable<object?> GetEqualityComponents() => _entries.Cast<object?>();
}
