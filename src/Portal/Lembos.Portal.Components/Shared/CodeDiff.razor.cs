using Lembos.Components.Services;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class CodeDiff : ComponentBase
{
    [Inject] private PortalInterop Interop { get; set; } = null!;

    [Inject] private LayoutService Layout { get; set; } = null!;

    /// <summary>The left side: what was there before, or what was applied.</summary>
    [Parameter, EditorRequired] public string Before { get; set; } = string.Empty;

    /// <summary>The right side: what is there now.</summary>
    [Parameter, EditorRequired] public string After { get; set; } = string.Empty;

    [Parameter] public string BeforeLabel { get; set; } = "Before";

    [Parameter] public string AfterLabel { get; set; } = "After";

    /// <summary>What both sides are, in media-type terms, so the diff can pick a grammar.</summary>
    [Parameter] public string? ContentType { get; set; }

    /// <summary>
    /// Caps the height, as <see cref="CodeViewer.MaxHeight"/> does, and the diff scrolls past it. There is no cap by
    /// default, because a diff is read whole, and a box that scrolls inside a page that scrolls hides its end.
    /// </summary>
    [Parameter] public string? MaxHeight { get; set; }

    private readonly string _diffId = $"diff-{Guid.NewGuid():N}";
    private bool _ready;

    /// <summary>
    /// When on, only what changed, with a few lines around it. When off, everything, with what changed marked among
    /// the rest.
    /// </summary>
    private bool _compact = true;

    /// <summary>
    /// When on, the two sides in two columns. When off, one column, with what was removed above what replaced it.
    /// </summary>
    private bool _split;

    private (string Before, string After, bool Compact, bool Split)? _drawn;

    private void ToggleCompact() => _compact = !_compact;

    private void ToggleSplit() => _split = !_split;

    private static string ToggleClass(bool on) => on ? "code-diff-toggle code-diff-toggle-on" : "code-diff-toggle";

    private string MaxHeightStyle => MaxHeight is { Length: > 0 } height ? $"max-height:{height}" : string.Empty;

    protected override void OnInitialized() => Layout.MajorUpdateOccurred += OnThemeChanged;

    private void OnThemeChanged(object? sender, EventArgs e) =>
        _ = InvokeAsync(async () =>
        {
            if (_ready)
                await Interop.SetEditorThemeAsync(_diffId, Layout.IsDarkMode);
        });

    /// <remarks>
    /// The diff is drawn again only when a side or a switch changes. A diff rebuilt on every render would lose the
    /// reader's place.
    /// </remarks>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!RendererInfo.IsInteractive || _drawn == (Before, After, _compact, _split))
            return;

        _drawn = (Before, After, _compact, _split);

        var ready = await Interop.CreateDiffAsync(
            _diffId, Before, After, ContentType, Layout.IsDarkMode, MaxHeight, _compact, _split);

        if (ready == _ready)
            return;

        _ready = ready;
        StateHasChanged();
    }

    public async ValueTask DisposeAsync()
    {
        Layout.MajorUpdateOccurred -= OnThemeChanged;
        await Interop.DisposeEditorAsync(_diffId);
    }
}
