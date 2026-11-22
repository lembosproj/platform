using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class ResourcePanels : ComponentBase
{
    /// <summary>One resource's panel.</summary>
    /// <param name="Mark">
    /// What happened to it, as one word, such as "drifted" or "created". Null where nothing did.
    /// </param>
    /// <param name="Tone">
    /// The colour of <paramref name="Mark"/>. It is <c>drift</c>, drawn as a warning, or the tone of a planned change:
    /// <c>add</c>, <c>change</c> or <c>destroy</c>.
    /// </param>
    /// <param name="Body">What the panel shows once opened.</param>
    public sealed record Panel(string Address, string? Mark, string? Tone, RenderFragment Body);

    /// <summary>The panels in the order they are listed. The first one opens at first.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<Panel> Panels { get; set; } = [];

    /// <summary>What the list holds, in a sentence over it.</summary>
    [Parameter, EditorRequired] public string Summary { get; set; } = string.Empty;

    /// <summary>How many more there are than the panels name.</summary>
    [Parameter] public int Omitted { get; set; }

    /// <summary>
    /// The panels that the reader opened or closed, by address. The rest are open or closed as
    /// <see cref="OpensAtFirst"/> says.
    /// </summary>
    private readonly Dictionary<string, bool> _chosen = new(StringComparer.Ordinal);

    /// <summary>Whether a panel is open. It is as the reader left it, or else as it opens at first.</summary>
    internal bool IsOpen(Panel panel) => _chosen.TryGetValue(panel.Address, out var open) ? open : OpensAtFirst(panel);

    /// <summary>
    /// Only the first panel opens at first. The rest show only their headings, so a large module draws one editor until
    /// the reader asks for more.
    /// </summary>
    internal bool OpensAtFirst(Panel panel) => Panels.Count > 0 && Panels[0].Address == panel.Address;

    internal bool AnyOpen => Panels.Any(IsOpen);

    private void SetOpen(Panel panel, bool open) => _chosen[panel.Address] = open;

    private void ToggleAll()
    {
        var open = !AnyOpen;

        foreach (var panel in Panels)
            _chosen[panel.Address] = open;
    }
}
