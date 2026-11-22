using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// The facts known about one intent, keyed by <see cref="PolicyFact.Field"/>. A fact not supplied and a fact supplied
/// as empty stay different.
/// </summary>
public sealed class PolicyFacts
{
    public static readonly PolicyFacts None = new(new Dictionary<string, IReadOnlyList<string?>>(StringComparer.Ordinal));

    // A scalar fact holds exactly one value; a set fact any number, none included.
    private readonly Dictionary<string, IReadOnlyList<string?>> _values;

    private PolicyFacts(Dictionary<string, IReadOnlyList<string?>> values) => _values = values;

    public int Count => _values.Count;

    public bool IsEmpty => _values.Count == 0;

    /// <summary>Field names supplied, for diagnostics when a rule could not be evaluated.</summary>
    public IReadOnlyCollection<string> SuppliedFields => _values.Keys;

    /// <summary>A scalar fact's value. A set fact is read with <see cref="TryGetAll"/>.</summary>
    public bool TryGet(PolicyFact fact, out string? value)
    {
        value = null;

        if (fact.IsSet || !_values.TryGetValue(fact.Field, out var values))
            return false;

        value = values[0];
        return true;
    }

    /// <summary>Every value a fact was supplied with — one for a scalar fact, any number for a set fact.</summary>
    public bool TryGetAll(PolicyFact fact, out IReadOnlyList<string?> values) =>
        _values.TryGetValue(fact.Field, out values!);

    public bool Contains(PolicyFact fact) => _values.ContainsKey(fact.Field);

    public static Builder Create() => new();

    /// <summary>
    /// Accumulates facts for one intent. It rejects a duplicate field rather than overwriting it: two contributors that
    /// disagree about one fact are a bug in the caller, and the last writer would decide a guardrail by registration
    /// order.
    /// </summary>
    public sealed class Builder
    {
        private readonly Dictionary<string, IReadOnlyList<string?>> _values = new(StringComparer.Ordinal);

        public Builder Add(PolicyFact fact, string? value)
        {
            if (fact is null)
                throw new OrchestratorDomainException("A fact is required.");
            if (fact.IsSet)
                throw new OrchestratorDomainException(
                    $"Fact '{fact.Field}' is a set, supplied whole with {nameof(AddEach)}.");

            return Put(fact, [value]);
        }

        public Builder Add(PolicyFact fact, bool value) => Add(fact, value ? "true" : "false");

        public Builder Add(PolicyFact fact, int value) =>
            Add(fact, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        public Builder AddIfNotNull(PolicyFact fact, string? value) =>
            value is null ? this : Add(fact, value);

        /// <summary>
        /// A set fact, whole. An empty set is a value (the intent has none of them) and decides a rule. A set never
        /// supplied leaves the rule undecided.
        /// </summary>
        public Builder AddEach(PolicyFact fact, IEnumerable<string> values)
        {
            if (fact is null)
                throw new OrchestratorDomainException("A fact is required.");
            if (!fact.IsSet)
                throw new OrchestratorDomainException($"Fact '{fact.Field}' holds one value, supplied with {nameof(Add)}.");
            ArgumentNullException.ThrowIfNull(values);

            return Put(fact, [.. values.Distinct(StringComparer.OrdinalIgnoreCase)]);
        }

        public PolicyFacts Build() => new(_values);

        private Builder Put(PolicyFact fact, IReadOnlyList<string?> values)
        {
            if (!_values.TryAdd(fact.Field, values))
                throw new OrchestratorDomainException(
                    $"Fact '{fact.Field}' was supplied twice for the same evaluation.");
            return this;
        }
    }
}
