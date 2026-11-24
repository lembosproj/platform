using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.WebUtilities;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class StatusBand : ComponentBase, IDisposable
{
    /// <summary>The outlet at the top of a detail page's Overview tab, where the band is drawn.</summary>
    public const string OverviewSection = "status-band-overview";

    /// <summary>
    /// The figures. Three to five.
    /// </summary>
    /// <remarks>
    /// The limit is not enforced, but it is real. At six figures the row wraps on a laptop into something that looks
    /// like two bands, and a reader stops treating it as one answer.
    /// </remarks>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    [Inject] private NavigationManager Navigation { get; set; } = null!;

    /// <summary>Each figure's label and tone, as the unseen copy reports them.</summary>
    private readonly Dictionary<object, (string Label, Color Tone)> _figures = [];

    private IReadOnlyList<string> Attention =>
        [.. _figures.Values.Where(figure => NeedsAttention(figure.Tone)).Select(figure => figure.Label).Distinct()];

    private Color Worst => _figures.Values.Any(figure => figure.Tone == Color.Error) ? Color.Error : Color.Warning;

    /// <summary>The Overview is the first tab, so a page with no tab in its address is on it too.</summary>
    private bool OnOverview =>
        QueryHelpers.ParseQuery(new Uri(Navigation.Uri).Query).TryGetValue("tab", out var tab) is false
        || string.Equals(tab, TabKeys.Overview, StringComparison.OrdinalIgnoreCase);

    private string OverviewHref => new Uri(Navigation.Uri).AbsolutePath;

    private static bool NeedsAttention(Color tone) => tone is Color.Warning or Color.Error;

    protected override void OnInitialized() => Navigation.LocationChanged += OnLocationChanged;

    /// <summary>A figure's label and tone, from the unseen copy. Draws the chip again only when what it says changed.</summary>
    internal void Report(object figure, string label, Color tone)
    {
        if (_figures.TryGetValue(figure, out var known) && known == (label, tone))
            return;

        var before = Attention;
        _figures[figure] = (label, tone);

        if (!before.SequenceEqual(Attention))
            _ = InvokeAsync(StateHasChanged);
    }

    internal void Forget(object figure)
    {
        if (_figures.Remove(figure))
            _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>The chip shows off the Overview only, so a change of tab draws it again.</summary>
    private void OnLocationChanged(object? sender, LocationChangedEventArgs args) => _ = InvokeAsync(StateHasChanged);

    public void Dispose() => Navigation.LocationChanged -= OnLocationChanged;
}
