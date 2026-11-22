using System.Security.Claims;
using Bunit;
using Lembos.Components.Layout;
using Lembos.Components.Models;
using Lembos.Components.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The chrome both browser apps share: the account menu, the theme toggle and the redirect to sign-in.
/// </summary>
/// <remarks>
/// One copy each since #53, so the differences that used to live between Identity's copy and the Portal's are
/// now parameters — and what each parameter promises is held here.
/// </remarks>
[TestClass]
public class SharedChromeTests : PortalTestContext
{
    // Why: the return URL is a place to send somebody straight after they sign in. Taken whole from the address
    // bar, a crafted link could make that place another site.
    [TestMethod]
    public void RedirectToLogin_CarriesARelativeReturnUrl()
    {
        Navigation.NavigateTo("workspace/components?q=checkout");

        Render<RedirectToLogin>();

        Assert.AreEqual(
            $"{Navigation.BaseUri}account/login?returnUrl=%2Fworkspace%2Fcomponents%3Fq%3Dcheckout",
            Navigation.Uri);
    }

    [TestMethod]
    public void RedirectToLogin_GoesToTheLoginPathItIsGiven()
    {
        Navigation.NavigateTo("profile");

        Render<RedirectToLogin>(parameters => parameters.Add(redirect => redirect.LoginPath, "/signin"));

        Assert.StartsWith($"{Navigation.BaseUri}signin?returnUrl=%2Fprofile", Navigation.Uri);
    }

    [TestMethod]
    public void ProfileMenu_SignedOut_OffersSignIn_WhereTheHostHasOne()
    {
        Authorization.SetNotAuthorized();

        var portal = Render<ProfileMenu>(parameters => parameters.Add(menu => menu.SignInHref, "/account/login"));
        var identity = Render<ProfileMenu>();

        Assert.AreEqual("/account/login", portal.Find("a").GetAttribute("href"));
        Assert.AreEqual(string.Empty, identity.Markup.Trim());
    }

    [TestMethod]
    public void ProfileMenu_SignedIn_ShowsWhoAndPostsSignOut()
    {
        Authorization.SetAuthorized("Ada Lovelace");
        Authorization.SetClaims(new Claim("email", "ada@lembos.test"));

        var cut = Opened();

        Assert.Contains("Ada Lovelace", cut.Markup);
        Assert.Contains("ada@lembos.test", cut.Markup);
        Assert.Contains(">AL<", cut.Markup.Replace(" ", string.Empty));

        var form = cut.Find("form");
        Assert.AreEqual("/account/logout", form.GetAttribute("action"));
        Assert.AreEqual("post", form.GetAttribute("method"));
    }

    // Why: Identity is where roles are granted, so it shows them. The Portal decides what to offer from
    // permissions alone (ADR006), and a role chip there would suggest the role is what counts.
    [TestMethod]
    public void ProfileMenu_ListsRoles_OnlyWhenAskedTo()
    {
        Authorization.SetAuthorized("Ada Lovelace");
        Authorization.SetRoles("Maintainer");

        Assert.DoesNotContain("Maintainer", Opened(showRoles: false).Markup);
        Assert.Contains("Maintainer", Opened(showRoles: true).Markup);
    }

    // Why: the Portal sends the reader to Identity to manage their account rather than offering a form of its own;
    // Identity, which is the account, offers no link to itself.
    [TestMethod]
    public void ProfileMenu_LinksToTheAccount_OnlyWhereItLivesElsewhere()
    {
        Authorization.SetAuthorized("Ada Lovelace");

        var portal = Opened(manageAccountHref: "https://identity.lembos.test/");
        Assert.AreEqual("https://identity.lembos.test/",
            portal.FindAll("a").Single(link => link.TextContent.Contains("Manage account")).GetAttribute("href"));
    }

    [TestMethod]
    public void ProfileMenu_WithoutAManageLink_OffersNone()
    {
        Authorization.SetAuthorized("Ada Lovelace");

        Assert.DoesNotContain("Manage account", Opened().Markup);
    }

    // Why: a token that omits the name claim still names somebody, rather than a card that reads as a broken
    // session.
    [TestMethod]
    public void ProfileMenu_NamesTheReader_FromWhicheverClaimTheTokenCarries()
    {
        Authorization.SetAuthorized(string.Empty);
        Authorization.SetClaims(new Claim("preferred_username", "ada"));

        Assert.Contains("ada", Opened().Markup);
    }

    // Why: the toggle is an icon alone, and the icon shows the next mode rather than this one. Without a name a
    // screen reader announces an unlabelled button, and automation can find it only by its place in the bar.
    [TestMethod]
    [DataRow(ThemeMode.System, "Theme: System — switch to Light")]
    [DataRow(ThemeMode.Light, "Theme: Light — switch to Dark")]
    [DataRow(ThemeMode.Dark, "Theme: Dark — switch to System")]
    public void ThemeToggle_NamesTheModeAndWhereAClickGoes(ThemeMode mode, string name)
    {
        Services.GetRequiredService<LayoutService>().UpdateThemeModeState(mode);

        var cut = Render<ThemeToggle>();

        Assert.AreEqual(name, cut.Find("button").GetAttribute("aria-label"));
        Assert.AreEqual(name, cut.FindComponent<MudTooltip>().Instance.Text);
    }

    [TestMethod]
    public void ThemeToggle_Click_RenamesItselfForTheNewMode()
    {
        var cut = Render<ThemeToggle>();

        cut.Find("button").Click();

        Assert.AreEqual("Theme: Light — switch to Dark", cut.Find("button").GetAttribute("aria-label"));
    }

    private IRenderedComponent<MudPopoverProvider>? _popovers;

    // One provider per renderer: MudBlazor refuses a second, so every menu a test opens shares this one.
    private IRenderedComponent<MudPopoverProvider> Opened(bool showRoles = false, string? manageAccountHref = null)
    {
        var popovers = _popovers ??= Render<MudPopoverProvider>();
        var menu = Render<ProfileMenu>(parameters => parameters
            .Add(profile => profile.ShowRoles, showRoles)
            .Add(profile => profile.ManageAccountHref, manageAccountHref));

        menu.Find("button[aria-label=Account]").Click();

        popovers.WaitForAssertion(() => Assert.IsNotEmpty(popovers.FindAll("form")));
        return popovers;
    }
}
