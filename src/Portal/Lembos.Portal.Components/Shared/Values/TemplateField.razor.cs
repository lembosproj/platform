using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Values;

public partial class TemplateField : ComponentBase
{
    [Parameter] public string? Value { get; set; }

    [Parameter] public EventCallback<string?> ValueChanged { get; set; }

    /// <summary>The names an expression may read here, as the server lists them.</summary>
    [Parameter] public IReadOnlyList<string> Names { get; set; } = [];

    /// <summary>What a name reads, for the line under it. Null shows nothing.</summary>
    [Parameter] public Func<string, string?>? Describe { get; set; }

    [Parameter] public string? Placeholder { get; set; }

    [Parameter] public string? HelperText { get; set; }

    [Parameter] public string Label { get; set; } = "Template";

    private const string Open = "{{";
    private const string Close = "}}";

    private Task<IEnumerable<string>> Search(string? text, CancellationToken cancellation) =>
        Task.FromResult(Completions(text, Names));

    /// <summary>
    /// The template completed with each name that matches the text after its last unclosed {{. None when every {{ is
    /// closed, so the list opens only while an expression is being written.
    /// </summary>
    public static IEnumerable<string> Completions(string? text, IReadOnlyList<string> names)
    {
        var written = text ?? string.Empty;
        var open = written.LastIndexOf(Open, StringComparison.Ordinal);

        if (open < 0 || written.IndexOf(Close, open, StringComparison.Ordinal) >= 0)
            return [];

        var typed = written[(open + Open.Length)..].Trim();
        var before = written[..open];

        return names
            .Where(name => name.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Select(name => $"{before}{Open} {name} {Close}");
    }

    /// <summary>The name a completed template closes with, for the list to show it alone.</summary>
    private static string NameIn(string completed)
    {
        var open = completed.LastIndexOf(Open, StringComparison.Ordinal);
        return open < 0 ? completed : completed[(open + Open.Length)..].Replace(Close, string.Empty, StringComparison.Ordinal).Trim();
    }
}
