using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Components.Services;

/// <summary>The breadcrumbs, published by whichever page is rendered and shown in the app bar.</summary>
/// <remarks>
/// A service, because the page that knows the breadcrumbs and the bar that shows them are in different parts of the
/// tree.
/// <para>
/// The breadcrumbs remember which path they belong to. On a client-side navigation the layout clears them and the new
/// page publishes its own while it initialises, and nothing orders the two. Without the path, the clear could wipe
/// the new page's breadcrumbs just after they were published.
/// </para>
/// </remarks>
public sealed class BreadcrumbService(NavigationManager navigation)
{
    private List<BreadcrumbItem> _items = [];

    /// <summary>The path the current breadcrumbs were published for.</summary>
    private string? _path;

    public event Action? OnChanged;

    public IReadOnlyList<BreadcrumbItem> Items => _items;

    /// <summary>Replaces all breadcrumbs, and records them as belonging to the current path.</summary>
    public void Set(params BreadcrumbItem[] items)
    {
        _items = [.. items];
        _path = CurrentPath;
        OnChanged?.Invoke();
    }

    /// <summary>Drops the breadcrumbs if they belong to a page that is no longer in view.</summary>
    /// <remarks>
    /// It does nothing when the breadcrumbs already belong to the current path, because then the new page published
    /// them before this ran.
    /// </remarks>
    public void Clear()
    {
        if (string.Equals(_path, CurrentPath, StringComparison.Ordinal))
            return;

        _items = [];
        _path = null;
        OnChanged?.Invoke();
    }

    private string CurrentPath => new Uri(navigation.Uri).AbsolutePath;
}
