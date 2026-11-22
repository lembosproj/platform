using Lembos.Portal.Components.Configuration;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Layout;

/// <summary>The Portal's layout: the shared chrome, with the Portal's navigation and account menu.</summary>
public partial class PortalLayout : LayoutComponentBase, IDisposable
{
    [Inject] private IPortalConfiguration Configuration { get; set; } = null!;
    [Inject] private PortalSession Session { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;

    /// <summary>
    /// Identity's own account pages, at the same address the sign-in flow uses, so the menu always points at the
    /// issuer this Portal trusts.
    /// </summary>
    private string ManageAccountHref => $"{Configuration.IdentityUrl.TrimEnd('/')}/";

    protected override void OnInitialized() => Session.Ended += OnSessionEnded;

    /// <summary>
    /// Reloads the page once its session has ended. The reload is an HTTP request with no ticket behind its cookie, so
    /// it is challenged and goes to Identity. Where this browser is still signed in to Identity, the person comes
    /// straight back in. Where it is not, the browser goes to the sign-in page.
    /// </summary>
    private void OnSessionEnded() =>
        _ = InvokeAsync(() => Navigation.NavigateTo(Navigation.Uri, forceLoad: true));

    public void Dispose() => Session.Ended -= OnSessionEnded;
}
