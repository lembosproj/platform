using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Reference;

/// <summary>What the person chose to start from: one of the Portal's queries, or none for an empty operation.</summary>
public sealed record NewOperationChoice(ApiExample? Example);

public partial class NewOperation : ComponentBase
{
    /// <summary>An area as words, from the name of the file its queries are in: "SoftwareSystems" reads "Software systems".</summary>
    protected static string AreaTitle(string area) =>
        WordStart().Replace(area, match => " " + match.Value.ToLowerInvariant());

    [GeneratedRegex("(?<=[a-z])[A-Z]")]
    private static partial Regex WordStart();

    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;

    protected string? Search { get; set; }

    protected IReadOnlyList<IGrouping<string, ApiExample>> Groups =>
        [.. ApiExamples.All
            .Where(example => string.IsNullOrWhiteSpace(Search)
                || example.Name.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)
                || example.Area.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase))
            .GroupBy(example => example.Area)];

    protected void Choose(ApiExample? example) => Dialog.Close(DialogResult.Ok(new NewOperationChoice(example)));
}
