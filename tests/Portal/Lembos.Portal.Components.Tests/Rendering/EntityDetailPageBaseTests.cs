using Bunit;
using Lembos.Components.Services;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The part of every detail page that must not vary: its four states, and that the open tab and the open
/// dialog are addresses.
/// </summary>
/// <remarks>
/// Through <see cref="ProbeDetailPage"/>, which adds nothing of its own, so a failure here is the base class's
/// and is in every detail page the Portal has.
/// </remarks>
[TestClass]
public class EntityDetailPageBaseTests : PortalTestContext
{
    private static readonly Guid RoleId = Guid.Parse("0198a0e4-0000-7000-8000-000000000001");

    private readonly Probe<ProbeEntity> _probe = new() { Answer = _ => (null, new ProbeEntity("Maintainer")) };

    // The permissions the probe's dialogs are offered under. A test about refusal holds fewer.
    public EntityDetailPageBaseTests() =>
        Holding(PermissionNames.OrganizationRolesManage, PermissionNames.AutomationWorkflowsWrite);

    private IRenderedComponent<ProbeDetailPage> Open(string query = "", Guid? id = null, bool withTab = false)
    {
        Navigation.NavigateTo($"organization/roles/{id ?? RoleId}{query}");
        return Render<ProbeDetailPage>(parameters => parameters
            .Add(page => page.Probe, _probe)
            .Add(page => page.Id, id ?? RoleId)
            .Add(page => page.WithTab, withTab));
    }

    private static void Shows(IRenderedComponent<ProbeDetailPage> cut, string name) =>
        cut.WaitForAssertion(() => Assert.AreEqual(name, cut.Find("h1").TextContent));

    [TestMethod]
    public void WhileTheRequestIsInFlight_OnlyTheSpinnerShows_ThenTheEntity()
    {
        _probe.Hold = new TaskCompletionSource();

        var cut = Open();

        Assert.HasCount(1, cut.FindAll("[role=status]"));
        Assert.DoesNotContain("No such probe", cut.Markup);

        _probe.Hold.SetResult();

        Shows(cut, "Maintainer");
    }

    [TestMethod]
    public void AFailedRequest_ShowsTheError_AndRetryFetchesAgain()
    {
        _probe.Answer = _ => ("Not permitted to read roles.", null);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("Not permitted to read roles.", cut.Markup));
        Assert.DoesNotContain("No such probe", cut.Markup);

        _probe.Answer = _ => (null, new ProbeEntity("Maintainer"));
        cut.Find("button").Click();

        Shows(cut, "Maintainer");
    }

    // Why: an id that names nothing is a request that succeeded. Shown as a failure it offers a retry that can
    // never work; shown as a spinner it never resolves. It is its own state, and it says the link is stale.
    [TestMethod]
    public void AnIdThatNamesNothing_IsNotFound_NotAFailure()
    {
        _probe.Answer = _ => (null, null);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("No such probe", cut.Markup));
        Assert.IsEmpty(cut.FindAll("button"));
        Assert.IsEmpty(cut.FindAll("[role=status]"));
    }

    // Why: a page whose id names nothing must not go on to fetch that entity's children.
    [TestMethod]
    public void RelatedData_IsFetchedOnlyForAnEntityThatExists()
    {
        _probe.Answer = _ => (null, null);
        var missing = Open();
        missing.WaitForAssertion(() => Assert.Contains("No such probe", missing.Markup));

        Assert.AreEqual(0, _probe.EntityLoads);

        _probe.Answer = _ => (null, new ProbeEntity("Maintainer"));
        var found = Open();
        Shows(found, "Maintainer");

        Assert.AreEqual(1, _probe.EntityLoads);
    }

    // Why: the trail is published before the name is known, so it is never blank — and then corrected, so it
    // does not go on describing an entity with no name.
    [TestMethod]
    public void TheBreadcrumbTrail_EndsWithTheEntitysName_OnceLoaded()
    {
        var cut = Open();
        Shows(cut, "Maintainer");

        var trail = Services.GetRequiredService<BreadcrumbService>().Items;
        Assert.AreEqual("Maintainer", trail[^1].Text);
    }

    // Why: navigating from one role to another reuses the component. Fetching only on initialise would leave
    // the first role on screen under the second one's address.
    [TestMethod]
    public void AChangedRouteId_FetchesTheOtherEntity()
    {
        var other = Guid.Parse("0198a0e4-0000-7000-8000-000000000002");
        _probe.Answer = request => (null, new ProbeEntity(request.Id == other ? "Viewer" : "Maintainer"));

        var cut = Open();
        Shows(cut, "Maintainer");

        cut.Render(parameters => parameters.Add(page => page.Id, other));

        Shows(cut, "Viewer");
        Assert.AreEqual(other, _probe.Requests[^1].Id);
    }

    // Why: the router sets the route parameters again on every navigation, a query-string change too. A page that
    // read its entity again on each one went back to its loading state for every tab, sheet and filter.
    [TestMethod]
    public void AChangedQuery_KeepsTheEntityOnScreen_WithoutReadingItAgain()
    {
        var cut = Open();
        Shows(cut, "Maintainer");
        var reads = _probe.Requests.Count;

        cut.InvokeAsync(() => cut.Instance.SelectTab(1));
        cut.Render(parameters => parameters.Add(page => page.Id, RoleId));

        cut.WaitForAssertion(() => Assert.AreEqual("1", cut.Find("#tab").TextContent));
        Assert.AreEqual(reads, _probe.Requests.Count);
        Assert.IsEmpty(cut.FindAll("[role=status]"));
        Assert.AreEqual("Maintainer", cut.Find("h1").TextContent);
    }

    // Why: the router keeps the page when only the id changes. Reading the query only on the same path left the
    // first entity's tab open on the second, under an address that names no tab.
    [TestMethod]
    public void MovingToAnotherEntity_OpensTheTabItsAddressNames()
    {
        var other = Guid.Parse("0198a0e4-0000-7000-8000-000000000002");
        var cut = Open("?tab=audit");
        cut.WaitForAssertion(() => Assert.AreEqual("2", cut.Find("#tab").TextContent));

        Navigation.NavigateTo($"organization/roles/{other}");
        cut.Render(parameters => parameters.Add(page => page.Id, other));

        cut.WaitForAssertion(() => Assert.AreEqual(other, _probe.Requests[^1].Id));
        cut.WaitForAssertion(() => Assert.AreEqual("0", cut.Find("#tab").TextContent));
    }

    // Why: a link to another entity's dialog is followed from a page the router keeps, so its key has to be read
    // there too, or the link opens the page and not the dialog.
    [TestMethod]
    public void MovingToAnotherEntity_OpensTheDialogItsAddressNames()
    {
        var other = Guid.Parse("0198a0e4-0000-7000-8000-000000000002");
        var cut = Open();
        Shows(cut, "Maintainer");

        Navigation.NavigateTo($"organization/roles/{other}?dialog={ProbeDetailPage.RenameDialog}");
        cut.Render(parameters => parameters.Add(page => page.Id, other));

        cut.WaitForAssertion(() => Assert.HasCount(1, _probe.DialogsOpened));
    }

    // Why: the router focuses the page's h1 before a detail page has loaded its entity, when there is no title yet, so
    // a screen reader announced nothing about the page that opened. A refresh nobody asked for must not move focus.
    [TestMethod]
    public void ArrivingAtAnEntity_FocusesItsTitle_ButARefreshDoesNot()
    {
        var module = JSInterop.SetupModule("./_content/Lembos.Portal.Components/js/portal.js");
        var other = Guid.Parse("0198a0e4-0000-7000-8000-000000000002");

        var cut = Open();
        Shows(cut, "Maintainer");
        cut.WaitForAssertion(() => Assert.HasCount(1, module.Invocations["focusTitle"]));

        ActivityHub.Announce(new EntityActivity(RoleId, "role", "changed", 2, DateTimeOffset.UtcNow));
        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));
        Assert.HasCount(1, module.Invocations["focusTitle"]);

        Navigation.NavigateTo($"organization/roles/{other}");
        cut.Render(parameters => parameters.Add(page => page.Id, other));

        cut.WaitForAssertion(() => Assert.HasCount(2, module.Invocations["focusTitle"]));
    }

    [TestMethod]
    public void TheOpenTab_IsReadFromTheUrl_ByName()
    {
        var cut = Open("?tab=audit");

        cut.WaitForAssertion(() => Assert.AreEqual("2", cut.Find("#tab").TextContent));
    }

    // Why: a link from before a tab was renamed or removed should land on the page, not on whichever tab now
    // happens to sit where it did.
    [TestMethod]
    public void ATabNamingNothing_OpensTheFirst()
    {
        var cut = Open("?tab=teleport");

        Shows(cut, "Maintainer");
        Assert.AreEqual("0", cut.Find("#tab").TextContent);
    }

    [TestMethod]
    public void ATabLink_NamesTheTab()
    {
        var cut = Open();
        Shows(cut, "Maintainer");

        Assert.AreEqual($"/organization/roles/{RoleId}?tab=audit", cut.Instance.HrefFor(TabKeys.Audit));
    }

    // Why: so "the permissions tab of this role" is an address that survives a refresh and can be sent to
    // somebody. The first tab is the bare address, so links to the default view stay clean.
    [TestMethod]
    public void ChangingTab_WritesItToTheUrl()
    {
        var cut = Open();
        Shows(cut, "Maintainer");

        cut.InvokeAsync(() => cut.Instance.SelectTab(1));
        cut.WaitForAssertion(() => Assert.AreEqual("1", cut.Find("#tab").TextContent));
        Assert.AreEqual("tab=permissions", Query);

        cut.InvokeAsync(() => cut.Instance.SelectTab(0));
        cut.WaitForAssertion(() => Assert.AreEqual("0", cut.Find("#tab").TextContent));
        Assert.AreEqual(string.Empty, Query);
    }

    // Why: list tabs share the page parameters, so the next tab would otherwise open on the last one's page — an
    // empty page of a list that has rows, or a cursor that names a row of another list.
    [TestMethod]
    public void ChangingTab_DropsThePageAndItsCursor()
    {
        var cut = Open($"?tab=audit&page=3&after={PageInfos.After(3)}&before={PageInfos.Before(3)}");
        Shows(cut, "Maintainer");

        cut.InvokeAsync(() => cut.Instance.SelectTab(1));

        cut.WaitForAssertion(() => Assert.AreEqual("tab=permissions", Query));
    }

    // Why: a dialog named in a shared link opens for whoever follows it — once, after the entity it is seeded
    // from has arrived, and is then taken out of the address so a refresh does not open it again.
    [TestMethod]
    public void ADialogNamedInTheUrl_OpensOnce_AndLeavesTheUrl()
    {
        var cut = Open($"?dialog={ProbeDetailPage.RenameDialog}");

        Shows(cut, "Maintainer");
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, Query));
        Assert.HasCount(1, _probe.DialogsOpened);
    }

    // Why: a route may find its row in what the page reads beside the entity, as a component's spec versions are.
    // Asked before that read landed, it found no row, counted the key as handled, and the sheet never opened.
    [TestMethod]
    public void ADialogAboutARelatedRow_WaitsForTheReadBesideTheEntity()
    {
        // Given
        _probe.RelatedHold = new TaskCompletionSource();

        // When
        var cut = Open($"?dialog={ProbeDetailPage.RelatedDialog}&for=1.0.0");
        Shows(cut, "Maintainer");

        // Then
        Assert.IsEmpty(_probe.DialogsOpened);

        // When
        cut.InvokeAsync(() => _probe.RelatedHold.SetResult());

        // Then
        cut.WaitForAssertion(() => CollectionAssert.AreEqual(new[] { $"{ProbeDetailPage.RelatedDialog}:1.0.0" }, _probe.DialogsOpened));
    }

    // Why: these dialogs are seeded with the entity's current values. One opened over nothing is a form of
    // blanks that saves them.
    [TestMethod]
    public void ADialogNamedInTheUrl_DoesNotOpen_ForAnEntityThatDoesNotExist()
    {
        _probe.Answer = _ => (null, null);

        var cut = Open($"?dialog={ProbeDetailPage.RenameDialog}");

        cut.WaitForAssertion(() => Assert.Contains("No such probe", cut.Markup));
        Assert.IsEmpty(_probe.DialogsOpened);
    }

    [TestMethod]
    public void OpeningADialog_GoesThroughTheUrl()
    {
        var cut = Open();
        Shows(cut, "Maintainer");

        cut.InvokeAsync(() => cut.Instance.Open(ProbeDetailPage.RenameDialog));

        cut.WaitForAssertion(() => Assert.HasCount(1, _probe.DialogsOpened));
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, Query));
    }

    // Why: a stale or hand-edited key should show the page, not an error — and the address should stop
    // claiming a dialog is open when none is.
    [TestMethod]
    public void ADialogKeyNothingOnScreenDeclares_IsDroppedFromTheUrl()
    {
        var cut = Open("?tab=audit&dialog=teleport");

        Shows(cut, "Maintainer");
        cut.WaitForAssertion(() => Assert.AreEqual("tab=audit", Query));
        Assert.IsEmpty(_probe.DialogsOpened);
    }

    // Why: a tab's dialog is named in the same address as the page's. Dropping every key the page itself does not
    // open would close the tab's before it could open it.
    [TestMethod]
    public void ADialogKeyATabDeclares_IsLeftForTheTab()
    {
        var cut = Open($"?dialog={ProbeTab.TabDialog}", withTab: true);

        Shows(cut, "Maintainer");
        cut.WaitForAssertion(() => Assert.AreSequenceEqual([ProbeTab.TabDialog], _probe.DialogsOpened));
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, Query));
    }

    // Why: a dialog key is an address, so it reaches the dialog without passing the PermissionView that hid its
    // button. Opened anyway, it is a form whose only outcome is a refusal.
    [TestMethod]
    public void ADialogLink_OpensNothing_ForAReaderWithoutItsPermission()
    {
        Holding(PermissionNames.OrganizationRolesRead);

        var cut = Open($"?dialog={ProbeDetailPage.RenameDialog}");

        Shows(cut, "Maintainer");
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, Query));
        Assert.IsEmpty(_probe.DialogsOpened);
    }

    // Why: "remove this member" is an address too, so the dialog has to know which row it was opened for — and
    // both halves leave the address together once it closes.
    [TestMethod]
    public void ADialogAboutARow_OpensForTheRowTheUrlNames()
    {
        var cut = Open($"?dialog={ProbeDetailPage.RemoveDialog}&for=writer");

        Shows(cut, "Maintainer");
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, Query));
        Assert.AreSequenceEqual(["remove:writer"], _probe.DialogsOpened);
    }

    // Why: a link to a row since removed must not open the dialog over a different row, or over none.
    [TestMethod]
    public void ADialogAboutARowThatIsGone_OpensNothing_AndLeavesTheUrl()
    {
        var cut = Open($"?dialog={ProbeDetailPage.RemoveDialog}&for=owner");

        Shows(cut, "Maintainer");
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, Query));
        Assert.IsEmpty(_probe.DialogsOpened);
    }

    [TestMethod]
    public void OpeningADialogAboutARow_PutsTheRowInTheUrl()
    {
        var cut = Open("?tab=permissions");
        Shows(cut, "Maintainer");

        cut.InvokeAsync(() => cut.Instance.Open(ProbeDetailPage.RemoveDialog, "reader"));

        cut.WaitForAssertion(() => Assert.AreSequenceEqual(["remove:reader"], _probe.DialogsOpened));
        cut.WaitForAssertion(() => Assert.AreEqual("tab=permissions", Query));
    }

    // ── Keeping up ──

    // Why: followed from the route before the first read, so nothing committed during the read is missed —
    // and the page is what follows, not the three that used to opt in.
    [TestMethod]
    public void ThePage_FollowsItsRouteId_BeforeTheFirstRead()
    {
        _probe.Hold = new TaskCompletionSource();

        Open();

        Assert.Contains(ActivityKey.Entity(RoleId), ActivityHub.Followed);
    }

    // Why: navigating from one entity of this type to another reuses the component, and a page still
    // following the first would re-read for changes to something it no longer shows.
    [TestMethod]
    public void AChangedRouteId_FollowsTheOtherEntity_AndLetsTheFirstGo()
    {
        var other = Guid.Parse("0198a0e4-0000-7000-8000-000000000002");
        var cut = Open();
        Shows(cut, "Maintainer");

        Navigation.NavigateTo($"organization/roles/{other}");
        cut.Render(parameters => parameters.Add(page => page.Id, other));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains(ActivityKey.Entity(other), ActivityHub.Followed);
            Assert.DoesNotContain(ActivityKey.Entity(RoleId), ActivityHub.Followed);
        });
    }

    // Why: an announcement about the entity re-reads it quietly — no spinner, no lost scroll — which is
    // the whole point of following rather than reloading.
    [TestMethod]
    public void AnAnnouncement_ReReadsTheEntity_WithoutTheLoadingState()
    {
        var cut = Open();
        Shows(cut, "Maintainer");
        var reads = _probe.Requests.Count;
        _probe.Answer = _ => (null, new ProbeEntity("Renamed"));

        ActivityHub.Announce(new EntityActivity(RoleId, "role", "changed", 2, DateTimeOffset.UtcNow));

        Shows(cut, "Renamed");
        Assert.AreEqual(reads + 1, _probe.Requests.Count);
        Assert.IsEmpty(cut.FindAll("[role=status]"));
    }

    // Why: leaving the page must let go of its keys, or a pod keeps streams open for pages nobody is on.
    [TestMethod]
    public void LeavingThePage_LetsGoOfWhatItFollowed()
    {
        var cut = Open();
        Shows(cut, "Maintainer");

        cut.Instance.Dispose();

        Assert.IsEmpty(ActivityHub.Followed);
    }
}
