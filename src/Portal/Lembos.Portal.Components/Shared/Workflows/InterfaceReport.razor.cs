using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class InterfaceReport : ComponentBase
{
    /// <summary>A <c>SourceInterfaceState</c>: <c>Read</c> or <c>Unreadable</c>.</summary>
    [Parameter, EditorRequired] public string State { get; set; } = null!;

    /// <summary>Why the interface could not be read. Set only when it could not be read.</summary>
    [Parameter] public string? Message { get; set; }

    [Parameter] public int Inputs { get; set; }

    [Parameter] public int Outputs { get; set; }

    /// <summary>The provider configurations the module needs from whoever calls it.</summary>
    [Parameter] public int Providers { get; set; }

    private bool IsRead => string.Equals(State, "Read", StringComparison.Ordinal);

    /// <summary>
    /// What it declares, leaving out the kinds it has none of: a chart publishes no outputs and needs no providers, and
    /// saying so on every chart's reading would be noise.
    /// </summary>
    private string Declared
    {
        get
        {
            (int Count, string Noun)[] declared = [(Inputs, "input"), (Outputs, "output"), (Providers, "provider")];
            string[] kinds =
            [
                .. declared
                    .Where(kind => kind.Count > 0)
                    .Select(kind => $"{kind.Count} {kind.Noun}{(kind.Count == 1 ? "" : "s")}")
            ];

            return kinds.Length == 0 ? "declares nothing" : string.Join(", ", kinds);
        }
    }
}
