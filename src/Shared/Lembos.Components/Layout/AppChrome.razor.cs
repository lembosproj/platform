using System.Reflection;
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
    /// Buttons above the documentation link that the version chip opens: what is about the app rather than a part of
    /// it, such as the Portal's Platform API page. Each a full-width small button, as the account menu's are; the
    /// first, filled, is the menu's main action.
    /// </summary>
    [Parameter] public RenderFragment? VersionMenu { get; set; }

    /// <summary>
    /// What a host puts in the bar beside the account menu, such as the Portal's inbox bell. It is a slot because what
    /// it shows depends on permissions, so it belongs to the host and not to this library (ADR017).
    /// </summary>
    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>
    /// The host's search, at the start of the bar before the trail on a desktop, and beside the actions on a phone. A
    /// slot for the same reason as <see cref="Actions"/>: what it searches is the host's.
    /// </summary>
    [Parameter] public RenderFragment? Search { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The host app's version, not this library's, read once for the life of the process.</summary>
    private static readonly string AppVersion =
        (Assembly.GetEntryAssembly() ?? typeof(AppChrome).Assembly).GetDisplayVersion();

    /// <summary>
    /// The version without its pre-release part, which is all the chip has room for on the rail: <c>1.0.0-rc.2</c>
    /// would be cut. The chip's title gives the whole of it.
    /// </summary>
    private static readonly string AppRelease = AppVersion.Split('-')[0];

    private static readonly string? AppCommit = (Assembly.GetEntryAssembly() ?? typeof(AppChrome).Assembly).GetCommit();

    private static readonly bool IsPreRelease = AppVersion.Contains('-');

    private const string DocumentationUrl = "https://lembos.dev/docs";

    private static readonly string Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;

    /// <summary>Whether the drawer is expanded. On a desktop it never is; on a phone this is the overlay.</summary>
    private bool _drawerOpen;

    /// <summary>Whether the drawer is currently the phone's overlay rather than the desktop's rail.</summary>
    /// <remarks>
    /// Below the drawer's breakpoint a mini drawer becomes a temporary one, which hides instead of collapsing and
    /// closes itself.
    /// </remarks>
    private bool _compact;

    private IReadOnlyList<BreadcrumbItem> _breadcrumbs = [];

    [Inject] private BreadcrumbService Breadcrumbs { get; set; } = null!;

    [Inject] private NavigationManager Navigation { get; set; } = null!;

    [Inject] private IBrowserViewportService Viewport { get; set; } = null!;

    private string _path = string.Empty;

    protected override void OnInitialized()
    {
        // The trail is published by whichever page is rendered, and rendered here — the two are in different
        // parts of the tree, so a service is what connects them. Subscribing rather than polling means a
        // detail page can set the trail again once it knows the entity's name.
        Breadcrumbs.OnChanged += OnBreadcrumbsChanged;
        _breadcrumbs = Breadcrumbs.Items;

        Navigation.LocationChanged += OnLocationChanged;
        _path = new Uri(Navigation.Uri).AbsolutePath;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            // Fired immediately, so that _compact is already known below.
            await Viewport.SubscribeAsync(this, fireImmediately: true);

            // Above the breakpoint the drawer opens itself once the circuit starts, and it does so by writing its
            // own copy of Open rather than by raising OpenChanged. So it is open while this component still holds
            // false, and the drawer re-reads Open only when the value it is passed changes. Claiming the state it
            // is in makes the fold below a change, the only kind it acts on. These have to be separate renders:
            // assignments within one are batched, and the drawer would see only the last value.
            if (!_compact)
            {
                _drawerOpen = true;

                StateHasChanged();

                return;
            }
        }

        // On a desktop the drawer is always the rail. This settles rather than loops: once it is closed, nothing
        // re-renders to run it again.
        if (!_compact && _drawerOpen)
        {
            _drawerOpen = false;

            StateHasChanged();
        }
    }

    /// <summary>Accepts the drawer's own report of whether it is open.</summary>
    /// <remarks>
    /// The drawer closes itself when its overlay is dismissed, and this is how the phone's toggle learns it.
    /// <see cref="OnAfterRenderAsync"/> folds a desktop's drawer back to the rail.
    /// </remarks>
    private void OnDrawerOpenChanged(bool open) => _drawerOpen = open;

    async Task IBrowserViewportObserver.NotifyBrowserViewportChangeAsync(BrowserViewportEventArgs args)
    {
        var compact = args.Breakpoint is Breakpoint.Xs or Breakpoint.Sm;
        if (compact == _compact)
            return;

        _compact = compact;

        // Narrowing past the breakpoint turns the rail into an overlay, and an overlay that inherits an open state
        // covers the page nobody asked to leave. Widening makes the drawer open itself, as at start-up, so it is
        // folded back the same way: claim the state it is in, and the next render returns it to the rail.
        _drawerOpen = !_compact;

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

    /// <summary>Opens or closes the phone's overlay. A desktop has no control that calls it.</summary>
    private void ToggleDrawer()
    {
        _drawerOpen = !_drawerOpen;
    }

    public async ValueTask DisposeAsync()
    {
        Breadcrumbs.OnChanged -= OnBreadcrumbsChanged;
        Navigation.LocationChanged -= OnLocationChanged;

        await Viewport.UnsubscribeAsync(this);

        GC.SuppressFinalize(this);
    }
}
