using Microsoft.AspNetCore.Components;

namespace Lembos.Components.Layout;

public partial class ProfileMenu : ComponentBase
{
    /// <summary>Where the sign-out form posts.</summary>
    [Parameter] public string LogoutAction { get; set; } = "/account/logout";

    /// <summary>
    /// Offered to a reader who is not signed in. Null offers nothing. That suits Identity, whose own pages are the
    /// sign-in.
    /// </summary>
    [Parameter] public string? SignInHref { get; set; }

    /// <summary>
    /// Where the reader's account is managed: Identity, from the Portal. Null offers nothing, because on Identity the
    /// page behind the menu already is the account.
    /// </summary>
    /// <remarks>
    /// The Portal owns no credentials and must not look as if it does. A password form under its origin looks like a
    /// phishing page, and "type your password only on Identity" is advice a person can follow only while it is true.
    /// </remarks>
    [Parameter] public string? ManageAccountHref { get; set; }

    /// <summary>
    /// Whether to list the reader's roles. Identity shows them, because it is where they are granted. The Portal
    /// decides what to offer from permissions alone (ADR006), so a role chip there would mislead.
    /// </summary>
    [Parameter] public bool ShowRoles { get; set; }
}
