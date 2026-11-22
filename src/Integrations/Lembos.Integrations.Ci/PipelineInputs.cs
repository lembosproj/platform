namespace Lembos.Integrations.Ci;

/// <summary>
/// The inputs a pipeline passes, read from the environment.
/// </summary>
/// <remarks>
/// One name per input, and the variable name is derived from it: <c>client-id</c> is <c>LEMBOS_CLIENT_ID</c>. So a
/// wrapper maps its inputs without a table to keep in sync, and a refusal can name the input that the team set rather
/// than a variable the team never saw. Environment rather than arguments, because a runner may echo a command line,
/// and one of these inputs is a private key.
/// </remarks>
internal sealed class PipelineInputs(IReadOnlyDictionary<string, string?> environment)
{
    private readonly List<string> _missing = [];
    private readonly List<string> _invalid = [];

    public static string VariableFor(string input) => $"LEMBOS_{input.ToUpperInvariant().Replace('-', '_')}";

    public static PipelineInputs FromProcess() =>
        new(Environment.GetEnvironmentVariables()
            .Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value, StringComparer.Ordinal));

    /// <summary>Every problem found so far, each naming its input; empty when the inputs can be used.</summary>
    public IReadOnlyList<string> Problems =>
        [.. _missing.Select(input => $"'{input}' is required ({VariableFor(input)} is empty)."), .. _invalid];

    public string? Optional(string input) =>
        environment.TryGetValue(VariableFor(input), out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    public string Required(string input)
    {
        if (Optional(input) is { } value)
            return value;

        _missing.Add(input);
        return string.Empty;
    }

    /// <summary>An absolute http or https address, without the trailing slash a team may or may not write.</summary>
    public Uri? RequiredUrl(string input)
    {
        var value = Required(input);
        if (value.Length == 0)
            return null;

        if (Uri.TryCreate(value.TrimEnd('/'), UriKind.Absolute, out var url) && url.Scheme is "https" or "http")
            return url;

        _invalid.Add($"'{input}' must be an absolute http or https URL; got '{value}'.");
        return null;
    }

    public void Invalid(string problem) => _invalid.Add(problem);

    /// <summary>A variable the CI system sets for every job, such as <c>GITHUB_ACTIONS</c>; never an input.</summary>
    public string? SystemVariable(string name) => environment.GetValueOrDefault(name);
}
