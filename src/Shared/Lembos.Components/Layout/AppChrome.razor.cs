using System.Reflection;
using Lembos.Components.Icons;
using Lembos.Components.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using MudBlazor;
using MudBlazor.Services;

namespace Lembos.Components.Layout;

/// <summary>A Lembos web app's chrome: app bar, navigation drawer and content column.</summary>
public partial class AppChrome : ComponentBase, IBrowserViewportObserver, IAsyncDisposable
{
    /// <summary>The app's own entries in the drawer. Each needs an icon, because the rail shows only icons.</summary>
    [Parameter, EditorRequired] public RenderFragment NavigationMenu { get; set; } = null!;

    [Parameter, EditorRequired] public RenderFragment AccountMenu { get; set; } = null!;

    /// <summary>
    /// What a host puts in the bar beside the account menu, such as the Portal's inbox bell. It is a slot because what
    /// it shows depends on permissions, so it belongs to the host and not to this library (ADR017).
    /// </summary>
    [Parameter] public RenderFragment? Actions { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The host app's version, not this library's, read once for the life of the process.</summary>
    private static readonly string AppVersion =
        (Assembly.GetEntryAssembly() ?? typeof(AppChrome).Assembly).GetDisplayVersion();

    /// <summary>
    /// The version without its pre-release part, which is all the chip has room for on the rail: <c>1.0.0-rc.2</c>
    /// would be cut. The chip's title gives the whole of it.
    /// </summary>
    private static readonly string AppRelease = AppVersion.Split('-')[0];

    private bool _drawerOpen;

    /// <summary>
    /// The drawer state worked out from the cookie and the viewport, or <c>null</c> once the reader has toggled it.
    /// </summary>
    /// <remarks>
    /// Kept as a target, not applied once, because the drawer can overrule a plain assignment (see
    /// <see cref="OnDrawerOpenChanged"/>).
    /// </remarks>
    private bool? _target;

    /// <summary>Whether the drawer is currently the phone's overlay rather than the desktop's rail.</summary>
    /// <remarks>
    /// Below the drawer's breakpoint a mini drawer becomes a temporary one, which hides instead of collapsing and
    /// closes itself. A tap on a phone must not change the remembered preference.
    /// </remarks>
    private bool _compact;

    private IReadOnlyList<BreadcrumbItem> _breadcrumbs = [];

    [Inject] private BreadcrumbService Breadcrumbs { get; set; } = null!;

    [Inject] private NavigationManager Navigation { get; set; } = null!;

    [Inject] private LayoutService Layout { get; set; } = null!;

    [Inject] private IBrowserViewportService Viewport { get; set; } = null!;

    private string _path = string.Empty;

    private string ToggleDrawerIcon =>
        _drawerOpen ? LembosIcons.Ui.MenuOpen : LembosIcons.Ui.Menu;

    /// <summary>
    /// The desktop toggle's label. It says "collapse", not "hide", because the rail keeps every entry reachable. The
    /// phone has its own button beside this one in the bar.
    /// </summary>
    private string ToggleDrawerLabel => _drawerOpen ? "Collapse navigation" : "Expand navigation";

    protected override void OnInitialized()
    {
        // The trail is published by whichever page is rendered, and rendered here — the two are in different
        // parts of the tree, so a service is what connects them. Subscribing rather than polling means a
        // detail page can set the trail again once it knows the entity's name.
        Breadcrumbs.OnChanged += OnBreadcrumbsChanged;
        _breadcrumbs = Breadcrumbs.Items;

        Navigation.LocationChanged += OnLocationChanged;
        _path = new Uri(Navigation.Uri).AbsolutePath;

        // Prerender has no viewport to ask and no interop to ask it with, so the remembered preference is
        // the only thing available — and it is enough for the case that matters, which is somebody who
        // expanded the drawer once seeing it expanded on the next page rather than watching it widen after
        // the fact. With nothing remembered it is the rail, at every width: the labels cost a content column
        // of tables 144px, and they are one click away for whoever wants them, who is then remembered.
        _drawerOpen = Layout.CurrentLayoutState.DrawerOpen ?? false;
    }

    /// <remarks>
    /// The cookie is read again here, because the circuit is a different scope from the request that prerendered the
    /// page and starts without the value <see cref="OnInitialized"/> read.
    /// </remarks>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            // Subscribed before the preference is resolved, and fired immediately, so that _compact is
            // already known below — a remembered "expanded" must not reopen the overlay on a phone.
            await Viewport.SubscribeAsync(this, fireImmediately: true);

            var remembered = await Layout.ReadDrawerPreferenceAsync();

            _target = !_compact && remembered is true;

            // Above the breakpoint the drawer has already opened itself, and it did so by writing its own
            // copy of Open rather than by raising OpenChanged — so it is open while this layout still holds
            // false, and neither side knows. That divergence is self-sealing: the drawer re-reads Open only
            // when the value it is *passed* changes, and passing the false we already hold is not a change.
            //
            // So agree with it first. Claiming the state it is actually in costs nothing on screen, and it
            // makes the correction on the next pass a change — the only kind the drawer acts on. The two
            // have to be separate render passes, which is why this returns rather than falling through:
            // assignments within one pass are batched, and the drawer would see only the final value.
            //
            // Only above the breakpoint. Below it the drawer is a closed overlay, and claiming it is open
            // would throw it across the page for a frame.
            if (!_compact && _target is false)
            {
                _drawerOpen = true;

                StateHasChanged();

                return;
            }
        }

        // This settles rather than loops: once the value matches, nothing re-renders to run it again.
        if (_target is { } target && _drawerOpen != target)
        {
            _drawerOpen = target;

            StateHasChanged();
        }
    }

    /// <summary>Accepts the drawer's own report of whether it is open.</summary>
    /// <remarks>
    /// The drawer opens and closes itself, at start-up and whenever an overlay is dismissed, so this is the only way
    /// to know what it shows. <see cref="OnAfterRenderAsync"/> corrects the state a render later, which is the
    /// earliest the drawer can be told anything.
    /// </remarks>
    private void OnDrawerOpenChanged(bool open) => _drawerOpen = open;

    async Task IBrowserViewportObserver.NotifyBrowserViewportChangeAsync(BrowserViewportEventArgs args)
    {
        var compact = args.Breakpoint is Breakpoint.Xs or Breakpoint.Sm;
        if (compact == _compact)
            return;

        _compact = compact;

        // Narrowing past the breakpoint turns the rail into an overlay, and an overlay that inherits the
        // rail's open state covers the page nobody asked to leave. Widening leaves the drawer alone: the
        // rail is the honest default, and re-expanding on a resize would override a preference.
        if (_compact)
            _drawerOpen = false;

        await InvokeAsync(StateHasChanged);
    }

    Guid IBrowserViewportObserver.Id { get; } = Guid.NewGuid();

    ResizeOptions IBrowserViewportObserver.ResizeOptions { get; } = new()
    {
        NotifyOnBreakpointOnly = true
    };

    /// <summary>Clears the breadcrumbs whenever the page changes, before the new page publishes its own.</summary>
    /// <remarks>
    /// Without this, a page that publishes no breadcrumbs, such as an error page, would show those of the page the
    /// reader came from. <see cref="BreadcrumbService.Clear"/> keeps breadcrumbs the new page has already published.
    /// </remarks>
    private void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        var path = new Uri(args.Location).AbsolutePath;

        // Query-only changes are the same page filtering itself, and clearing there would blank the trail on
        // every keystroke of a search box.
        if (string.Equals(path, _path, StringComparison.Ordinal))
            return;

        _path = path;
        Breadcrumbs.Clear();
    }

    private void OnBreadcrumbsChanged()
    {
        _breadcrumbs = Breadcrumbs.Items;

        // The page sets these during its own lifecycle, which is not this component's render pass.
        InvokeAsync(StateHasChanged);
    }

    /// <remarks>
    /// The preference is saved only here. When the drawer closes itself, the reader has not chosen anything. Saving
    /// that, or a toggle of the phone's overlay, would let one tap on a phone decide how the drawer opens on a desktop.
    /// </remarks>
    private async Task ToggleDrawerAsync()
    {
        // The resolved default stops applying the moment there is a choice to apply instead.
        _target = null;

        _drawerOpen = !_drawerOpen;

        if (!_compact)
            await Layout.SetDrawerOpenAsync(_drawerOpen);
    }

    public async ValueTask DisposeAsync()
    {
        Breadcrumbs.OnChanged -= OnBreadcrumbsChanged;
        Navigation.LocationChanged -= OnLocationChanged;

        await Viewport.UnsubscribeAsync(this);

        GC.SuppressFinalize(this);
    }
}
