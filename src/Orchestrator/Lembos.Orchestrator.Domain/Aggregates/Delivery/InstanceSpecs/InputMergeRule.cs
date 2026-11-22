using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>How a layer's value for one input lies over what the layers above it say.</summary>
public enum InputMergeMode
{
    /// <summary>
    /// Laid over what is above: an object or a map member by member, a list item by item — matched by a key where its
    /// items are objects, appended where nothing matches.
    /// </summary>
    Merge,

    /// <summary>
    /// Instead of what is above: what this layer leaves out falls to the blueprint, not to the layer above.
    /// </summary>
    Override
}

/// <summary>
/// The rule one environment or slot layer applies to one input: merge over the layers above, or override them. For a
/// merged list of objects, it also names the member that says which item is which.
/// </summary>
/// <remarks>
/// Per input, because one layer may want both: a slot that adds one port to the list above and replaces the
/// annotations outright. Without a rule, an object or a map merges member by member, and anything else, a list
/// included, is replaced.
/// </remarks>
public sealed class InputMergeRule : ValueObject
{
    /// <summary>
    /// An input, or a property of one (<c>ingress.annotations</c>), so a collection nested in an object merges or is
    /// replaced on its own. Never a list item: the list's key matches items.
    /// </summary>
    public string InputName { get; private set; } = null!;

    public InputMergeMode Mode { get; private set; }

    /// <summary>
    /// For a list of objects merged: the member an item is matched on. Null merges a list of plain values by value, and
    /// says nothing for an override or an object.
    /// </summary>
    public string? Key { get; private set; }

    // EF Core
    private InputMergeRule() { }

    public InputMergeRule(string inputName, InputMergeMode mode, string? key = null)
    {
        if (string.IsNullOrWhiteSpace(inputName) || inputName.Contains('['))
            throw new OrchestratorDomainException($"A merge rule names an input or a property of one, not '{inputName}'.");

        if (mode == InputMergeMode.Override && !string.IsNullOrWhiteSpace(key))
        {
            throw new OrchestratorDomainException(
                $"'{inputName}' overrides what is above, so it matches no items: a key says nothing there.");
        }

        InputName = inputName.Trim();
        Mode = mode;
        Key = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    public static InputMergeRule Merge(string inputName, string? key = null) => new(inputName, InputMergeMode.Merge, key);

    public static InputMergeRule Override(string inputName) => new(inputName, InputMergeMode.Override);

    public override string ToString() =>
        Mode == InputMergeMode.Override ? $"{InputName}:override" : Key is null ? $"{InputName}:merge" : $"{InputName}:merge({Key})";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return InputName;
        yield return Mode;
        yield return Key;
    }
}
