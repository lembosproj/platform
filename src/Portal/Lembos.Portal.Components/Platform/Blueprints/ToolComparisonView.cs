using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Platform.Blueprints;

/// <summary>
/// How one level's inputs and outputs compare with what its tool declared when it was last read. It gives the words
/// that the level's tables and sheets show: a row that differs or that the tool does not declare, the rows that the
/// tool declares and the level does not take, and which rows belong to the tool and are changed there (ADR018).
/// </summary>
/// <remarks>
/// The server makes the comparison. This class only puts it into words, with the tool's own name for itself.
/// </remarks>
public sealed class ToolComparisonView
{
    private const string Same = "Same";
    private const string Differs = "Differs";
    private const string NotInTool = "NotInTool";
    private const string NotTaken = "NotTaken";

    private readonly IReadOnlyDictionary<string, IToolInputComparisonFields> _inputs;
    private readonly IReadOnlyDictionary<string, IToolOutputComparisonFields> _outputs;

    private ToolComparisonView(string tool, IToolComparisonFields? comparison)
    {
        Tool = tool;
        _inputs = (comparison?.Inputs ?? []).ToDictionary(row => row.Name, row => (IToolInputComparisonFields)row, StringComparer.Ordinal);
        _outputs = (comparison?.Outputs ?? []).ToDictionary(row => row.Name, row => (IToolOutputComparisonFields)row, StringComparer.Ordinal);
    }

    /// <summary>
    /// The name of the level's tool in a sentence that says a row is the tool's: <c>module</c> or <c>chart</c>.
    /// </summary>
    public string Tool { get; }

    /// <summary>
    /// For a level that was never read, or that was read from a source it no longer names. Nothing is compared, and no
    /// row is the tool's.
    /// </summary>
    public static ToolComparisonView None(string tool) => new(Word(tool), null);

    /// <param name="tool">The level's tool, as its version names it: <c>Terraform</c> or <c>Helm</c>.</param>
    public static ToolComparisonView Of(string tool, ILevelToolComparisonFields? reading) =>
        reading?.Comparison is { OfSource: true } comparison ? new ToolComparisonView(Word(tool), comparison) : None(tool);

    /// <summary>What a level's tool is called in a sentence.</summary>
    public static string Word(string tool) =>
        string.Equals(tool, Tools.Helm, StringComparison.OrdinalIgnoreCase) ? "chart" : "module";

    /// <summary>
    /// What the tool declares of an input, when it declares an input that the level takes. It is null when the input
    /// belongs to the version alone.
    /// </summary>
    public IToolInputComparisonFields? DeclaredInput(string name) =>
        _inputs.GetValueOrDefault(name) is { Comparison: Same or Differs } row ? row : null;

    /// <summary>
    /// What the tool declares of an output, when it declares an output that the level takes. It is null when the output
    /// belongs to the version alone.
    /// </summary>
    public IToolOutputComparisonFields? DeclaredOutput(string name) =>
        _outputs.GetValueOrDefault(name) is { Comparison: Same or Differs } row ? row : null;

    /// <summary>
    /// What each input's row says about how the input compares with the tool, by input name. It holds only the inputs
    /// that differ or that the tool does not declare.
    /// </summary>
    public IReadOnlyDictionary<string, string> InputRemarks =>
        Remarks(_inputs.Values.Select(row => (row.Name, row.Comparison, row.Aspects)));

    /// <summary>
    /// What each output's row says about how the output compares with the tool, by output name, as for inputs.
    /// </summary>
    public IReadOnlyDictionary<string, string> OutputRemarks =>
        Remarks(_outputs.Values.Select(row => (row.Name, row.Comparison, row.Aspects)));

    /// <summary>
    /// The inputs that the tool declares and the level does not take, as a sentence shown under the inputs table. It is
    /// null when there are none.
    /// </summary>
    public string? InputsNotTaken => NotTakenSentence([.. _inputs.Values.Where(row => row.Comparison == NotTaken).Select(row => row.Name)], "inputs");

    /// <summary>Likewise for its outputs.</summary>
    public string? OutputsNotTaken => NotTakenSentence([.. _outputs.Values.Where(row => row.Comparison == NotTaken).Select(row => row.Name)], "outputs");

    /// <summary>
    /// The sentence that a row's sheet shows when the tool declares the row, and where the version differs from it.
    /// </summary>
    public string DeclaredSentence(IReadOnlyList<string> aspects) =>
        $"Declared by the {Tool}: what it declares is changed in the {Tool}, then imported."
        + (aspects.Count > 0 ? $" This version differs from it in {Join(aspects)}; importing takes the {Tool}'s." : string.Empty);

    private IReadOnlyDictionary<string, string> Remarks(IEnumerable<(string Name, string Comparison, IReadOnlyList<string> Aspects)> rows) =>
        rows.Select(row => (row.Name, Remark: row.Comparison switch
        {
            Differs => $"differs from the {Tool}: {string.Join(", ", row.Aspects)}",
            NotInTool => $"not in the {Tool}",
            _ => null
        }))
            .Where(row => row.Remark is not null)
            .ToDictionary(row => row.Name, row => row.Remark!, StringComparer.Ordinal);

    /// <summary>How many names a sentence lists before it counts the rest — a chart can declare hundreds.</summary>
    private const int Listed = 5;

    private string? NotTakenSentence(IReadOnlyList<string> names, string rows) =>
        names.Count == 0
            ? null
            : $"The {Tool} also declares {Join(names.Count > Listed ? [.. names.Take(Listed), $"{names.Count - Listed} more"] : names)}, "
              + $"which this version does not take. Import its {rows} from \"Applying it\" to take {(names.Count == 1 ? "it" : "them")}.";

    private static string Join(IReadOnlyList<string> words) =>
        words.Count switch
        {
            1 => words[0],
            _ => $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}"
        };
}
