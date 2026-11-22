using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// One labelled axis that distinguishes a <see cref="SlotDefinition"/> from its siblings: <c>region=eu-west-1</c>,
/// <c>country=DE</c>, <c>brand=lembos</c>.
/// </summary>
/// <remarks>
/// Open key/value pairs, not fixed columns, because what subdivides production differs per organization and changes
/// over time. A dimension says what a slot is for, not where it runs.
/// </remarks>
public sealed class SlotDimension : ValueObject
{
    private const int MaxLength = 63;

    public string Key { get; private set; } = null!;
    public string Value { get; private set; } = null!;

    // EF Core
    private SlotDimension() { }

    public SlotDimension(string key, string value)
    {
        Key = Validate(key, nameof(key));
        Value = Validate(value, nameof(value));
    }

    public static SlotDimension Of(string key, string value) => new(key, value);

    public override string ToString() => $"{Key}={Value}";

    /// <summary>Parses the <c>key=value</c> form used in manifests and rule definitions.</summary>
    public static bool TryParse(string? text, out SlotDimension result)
    {
        result = null!;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split('=');
        if (parts.Length != 2)
            return false;

        if (!IsValid(parts[0].Trim()) || !IsValid(parts[1].Trim()))
            return false;

        result = new SlotDimension(parts[0].Trim(), parts[1].Trim());
        return true;
    }

    public static SlotDimension Parse(string text) =>
        TryParse(text, out var result)
            ? result
            : throw new OrchestratorDomainException($"'{text}' is not a valid slot dimension (expected key=value).");

    /// <summary>Whether <paramref name="key"/> may name a dimension that a blueprint declares.</summary>
    public static bool IsValidKey(string? key) => key is not null && IsValid(key.Trim());

    private static string Validate(string candidate, string part)
    {
        var trimmed = candidate?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
            throw new OrchestratorDomainException($"Slot dimension {part} is required.");
        if (!IsValid(trimmed))
            throw new OrchestratorDomainException(
                $"Slot dimension {part} '{candidate}' must be 1-{MaxLength} characters of letters, " +
                "digits, hyphens, or underscores.");

        return trimmed;
    }

    private static bool IsValid(string value)
    {
        if (value.Length is 0 or > MaxLength)
            return false;

        foreach (var character in value)
        {
            var isAllowed = char.IsAsciiLetterOrDigit(character) || character is '-' or '_';

            if (!isAllowed)
                return false;
        }

        return true;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        // Keys are case-insensitive (a dimension named "Country" and "country" is one
        // axis), values are not (region identifiers are case-sensitive upstream).
        yield return Key.ToLowerInvariant();
        yield return Value;
    }
}
