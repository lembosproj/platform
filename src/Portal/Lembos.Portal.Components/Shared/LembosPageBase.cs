using Lembos.Components.Services;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The base class of every Portal page. It adds breadcrumbs to the URL state and dialogs that every component shares
/// (see <see cref="LembosComponentBase"/>).
/// </summary>
/// <remarks>
/// Named <c>…Base</c> rather than <c>LembosPage</c> because the shared markup skeleton in <c>Lembos.Components</c>
/// already has that name. The skeleton renders a page's loading, not-found and header states. The two work together: a
/// page inherits this class and renders the skeleton.
/// <para>
/// <b>Breadcrumbs set themselves.</b> A page declares what it <em>is</em> (see <see cref="Descriptor"/>), and the
/// trail follows from that. So no page can leave the previous page's trail on screen because it forgot to replace it.
/// </para>
/// </remarks>
public abstract class LembosPageBase : LembosComponentBase
{
    [Inject] protected BreadcrumbService Breadcrumbs { get; set; } = null!;

    /// <summary>
    /// What this page is. It drives the breadcrumb trail and nothing else. A page that needs no trail returns null,
    /// which clears the trail that the last page left.
    /// </summary>
    protected abstract PageDescriptor? Descriptor { get; }

    protected override bool ClearsUndeclaredDialogs => true;

    protected override void OnInitialized()
    {
        RefreshBreadcrumbs();
        base.OnInitialized();
    }

    /// <summary>
    /// Publishes the trail for the current <see cref="Descriptor"/>.
    /// </summary>
    /// <remarks>
    /// The base calls it on initialise. Call it again once a detail page knows the name of the thing it shows. The
    /// descriptor is read again each time, so a page that stores the name in a field and returns it from
    /// <see cref="Descriptor"/> needs nothing else.
    /// </remarks>
    protected void RefreshBreadcrumbs()
    {
        if (Trail is { Count: > 0 } trail)
            Breadcrumbs.Set([.. trail]);
        else
            Breadcrumbs.Clear();
    }

    /// <summary>
    /// The trail itself: the trail of the <see cref="Descriptor"/>, unless the page does not belong to any kind.
    /// </summary>
    /// <remarks>
    /// For the one page with no module and no kind: the home page. It still needs a trail that says where the reader
    /// is. An empty bar would look as if the layout had failed to load.
    /// </remarks>
    protected virtual IReadOnlyList<BreadcrumbItem>? Trail => Descriptor?.ToBreadcrumbs();
}
