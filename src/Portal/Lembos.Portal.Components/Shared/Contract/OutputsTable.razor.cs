using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Schema;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Contract;

public partial class OutputsTable : ComponentBase
{
    [Parameter, EditorRequired] public IReadOnlyList<IOutputDefinitionFields> Outputs { get; set; } = [];

    [Parameter] public string Empty { get; set; } = "Returns nothing.";

    /// <summary>
    /// Whether to show only the name, type and value columns. This is for reading what something publishes now.
    /// </summary>
    [Parameter] public bool Compact { get; set; }

    /// <summary>The current value of each output, by name, as JSON. Null leaves the column out.</summary>
    [Parameter] public IReadOnlyDictionary<string, string?>? Values { get; set; }

    /// <summary>Outputs whose value is never shown.</summary>
    [Parameter] public IReadOnlySet<string>? Sensitive { get; set; }

    [Parameter] public string ValuesLabel { get; set; } = "Value";

    private IReadOnlyList<string> Headings =>
    [
        "Name",
        "Type",
        .. !Compact ? ["Publisher", "Read from"] : Array.Empty<string>(),
        .. Values is not null ? [ValuesLabel] : Array.Empty<string>()
    ];

    /// <summary>The text shown for an output that the column holds no value for. Empty shows nothing.</summary>
    [Parameter] public string ValuesAbsent { get; set; } = "not published yet";

    /// <summary>Actions on an output, shown at the end of its own row.</summary>
    [Parameter] public RenderFragment<IOutputDefinitionFields>? RowActions { get; set; }

    /// <summary>
    /// A line under an output's name, by output name. On a blueprint's own page it says how the output relates to its
    /// tool.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string>? Remarks { get; set; }

    /// <summary>
    /// The type to read an output with where its version declares none, by output name. On an instance's page it is the
    /// type that the output's tool reported with the value at the last apply.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string>? ReportedTypes { get; set; }

    /// <summary>An output's value, or the member at <paramref name="path"/> of it.</summary>
    private string? ValueOf(string name, string path) =>
        Values?.GetValueOrDefault(name) is not { } json
            ? null
            : path.Length == 0
                ? json
                : SchemaText.ValueAt($"{{\"v\":{json}}}", "v", path);

    private readonly ContractTreeState _tree = new();

    private IReadOnlySet<string> ClosedFor(string name) => _tree.ClosedFor(name);

    private bool IsOpen(string name, ContractRow row) => _tree.IsOpen(name, row);

    private EventCallback ToggleFor(string name, ContractRow row) =>
        EventCallback.Factory.Create(this, () => _tree.Toggle(name, row));
}
