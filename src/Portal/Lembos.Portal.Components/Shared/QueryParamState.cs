using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Immutable snapshot of the current URL query parameters and the previous state,
/// enabling change detection. Passed to <see cref="LembosPageBase"/> lifecycle hooks.
/// </summary>
public sealed class QueryParamState
{
    private readonly IReadOnlyDictionary<string, string?> _current;
    private readonly IReadOnlyDictionary<string, string?> _previous;

    private QueryParamState(
        IReadOnlyDictionary<string, string?> current,
        IReadOnlyDictionary<string, string?> previous)
    {
        _current = current;
        _previous = previous;
    }

    /// <summary>All current query parameters.</summary>
    public IReadOnlyDictionary<string, string?> All => _current;

    /// <summary>Returns true if the given key is present in the current query string.</summary>
    public bool Has(string key) => _current.ContainsKey(key);

    /// <summary>Reads a raw string value for the given key, or null if absent.</summary>
    public string? Get(string key) => _current.TryGetValue(key, out var value) ? value : null;

    /// <summary>Reads and parses a typed value for the given key.</summary>
    public T? Get<T>(string key) where T : struct => TryParseValue<T>(Get(key));

    /// <summary>True when the key is present now but was absent before.</summary>
    public bool WasAdded(string key) => _current.ContainsKey(key) && !_previous.ContainsKey(key);

    /// <summary>True when the key was present before but is absent now.</summary>
    public bool WasRemoved(string key) => !_current.ContainsKey(key) && _previous.ContainsKey(key);

    /// <summary>True when the key was added or removed, or exists in both states with a different value.</summary>
    public bool WasChanged(string key)
    {
        var hasCurrent = _current.TryGetValue(key, out var currentVal);
        var hasPrevious = _previous.TryGetValue(key, out var previousVal);

        if (hasCurrent != hasPrevious) return true;
        if (!hasCurrent) return false;

        return !string.Equals(currentVal, previousVal, StringComparison.Ordinal);
    }

    /// <summary>Builds a <see cref="QueryParamState"/> from a URI and the previous parameter snapshot.</summary>
    internal static QueryParamState FromUri(string uri, IReadOnlyDictionary<string, string?> previous)
    {
        var parsed = ParseUri(uri);
        return new QueryParamState(parsed, previous);
    }

    /// <summary>
    /// Builds an initial <see cref="QueryParamState"/> where every param is treated as new
    /// (previous state is empty).
    /// </summary>
    internal static QueryParamState Initial(string uri)
    {
        var parsed = ParseUri(uri);
        var empty = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        return new QueryParamState(parsed, empty);
    }

    internal IReadOnlyDictionary<string, string?> Snapshot() => _current;

    private static Dictionary<string, string?> ParseUri(string uri)
    {
        var u = new Uri(uri);
        var parsed = QueryHelpers.ParseQuery(u.Query);
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in parsed)
            result[kvp.Key] = kvp.Value.ToString();
        return result;
    }

    private static T? TryParseValue<T>(string? value) where T : struct
    {
        if (value is null) return null;

        return typeof(T) switch
        {
            var t when t == typeof(Guid) => Guid.TryParse(value, out var g) ? (T)(object)g : null,
            var t when t == typeof(bool) => bool.TryParse(value, out var b) ? (T)(object)b : null,
            var t when t == typeof(int) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var i) ? (T)(object)i : null,
            _ => null
        };
    }
}
