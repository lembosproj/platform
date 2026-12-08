using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class DetailTabs : ComponentBase, IDisposable
{
    /// <summary>The open tab, as the page reads it from the address.</summary>
    [Parameter] public int Index { get; set; }

    [Parameter] public EventCallback<int> IndexChanged { get; set; }

    /// <summary>
    /// The page's <c>MudTabPanel</c>s. A panel's <c>Tag</c> is what it counts, as an <see cref="int"/>, or a
    /// <see cref="TabCounter"/> where only a read can say.
    /// </summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    private MudTabs? _tabs;

    /// <summary>The sections as the bar and the dropdown were last drawn.</summary>
    private IReadOnlyList<SectionOption> _drawn = [];

    private IReadOnlyList<MudTabPanel> Panels => _tabs?.Panels ?? [];

    /// <summary>
    /// Draws again when the panels no longer match what was drawn. Both happen in the panels' render, after this
    /// component's: they register with the tabs in their first, and take a count the page loaded later in the next,
    /// so the bar drawn before it showed the old count until a tab switch. It settles: a second render finds the same
    /// sections.
    /// </summary>
    protected override void OnAfterRender(bool firstRender)
    {
        ReadCounters();

        var sections = Sections;
        if (sections.SequenceEqual(_drawn))
            return;

        _drawn = sections;
        StateHasChanged();
    }

    private readonly CancellationTokenSource _disposed = new();

    /// <summary>The revision each panel's <see cref="TabCounter"/> was last asked at.</summary>
    private readonly Dictionary<MudTabPanel, int> _asked = [];

    private void ReadCounters()
    {
        foreach (var panel in Panels)
        {
            if (panel.Tag is not TabCounter counter)
                continue;

            var first = !_asked.TryGetValue(panel, out var asked);
            if (!first && asked == counter.Revision)
                continue;

            _asked[panel] = counter.Revision;
            _ = ReadAsync(panel, counter, first);
        }
    }

    /// <summary>
    /// The first read loses to a count the tab's own content reported first: that one was read after this one was
    /// asked, so it is the newer. A read asked because the revision moved is the newest there is, so it replaces what
    /// the content reported before. A read that a newer one overtook is dropped.
    /// </summary>
    private async Task ReadAsync(MudTabPanel panel, TabCounter counter, bool first)
    {
        try
        {
            if (await counter.Read(_disposed.Token) is { } count
                && _asked.GetValueOrDefault(panel) == counter.Revision
                && (!first || !_reported.ContainsKey(panel)))
                CountFor(panel, count);
        }
        catch (OperationCanceledException)
        {
            // The page went away first; nobody is reading the chip.
        }
    }

    public void Dispose()
    {
        _disposed.Cancel();
        _disposed.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Counts a tab's own content reported, for a tab the page cannot count before it is opened.</summary>
    private readonly Dictionary<MudTabPanel, int> _reported = [];

    /// <summary>
    /// What a tab's content counts, once it knows. Kept after the tab is left, so its chip stays on the bar.
    /// </summary>
    public void CountFor(MudTabPanel? panel, int count)
    {
        if (panel is null || (_reported.TryGetValue(panel, out var known) && known == count))
            return;

        _reported[panel] = count;
        _ = InvokeAsync(StateHasChanged);
    }

    /// <summary>Whether a tab's chip shows a count, so a list in it need not show the same count again.</summary>
    public bool Counts(MudTabPanel? panel) => panel is not null && CountOf(panel) is not null;

    private int? CountOf(MudTabPanel panel) =>
        (panel.Tag as int? ?? (_reported.TryGetValue(panel, out var reported) ? reported : null)) is > 0 and var count
            ? count
            : null;

    /// <summary>The tabs as the phone's section menu offers them: the same glyph, label and count.</summary>
    private IReadOnlyList<SectionOption> Sections =>
        [.. Panels.Select(panel => new SectionOption(panel.Text ?? string.Empty, panel.Icon, CountOf(panel)))];

    /// <summary>A tab's count, after its label (MudTabs' TabPanelHeader).</summary>
    private RenderFragment TabCount(MudTabPanel panel) => builder =>
    {
        if (CountOf(panel) is not { } count)
            return;

        builder.OpenComponent<CountChip>(0);
        builder.AddComponentParameter(1, nameof(CountChip.Count), count);
        builder.CloseComponent();
    };
}
