using Bunit;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The part of every list page that must not vary: its request states, and that search, facets and paging
/// live in the URL and drive the fetch.
/// </summary>
/// <remarks>
/// Through <see cref="ProbeListPage"/>, which adds nothing of its own — so a failure here is the base class's,
/// and every one of the Portal's list pages has it.
/// </remarks>
[TestClass]
public class EntityListPageBaseTests : PortalTestContext
{
    private readonly Probe<PagedItems<string>> _probe = new()
    {
        Answer = _ => (null, new PagedItems<string>(2, ["admin", "viewer"]))
    };

    public EntityListPageBaseTests() => Holding(PermissionNames.OrganizationRolesManage);

    private PageActivity Activity => Services.GetRequiredService<PageActivity>();

    private IRenderedComponent<ProbeListPage> Open(string query = "")
    {
        Navigation.NavigateTo($"organization/roles{query}");
        return Render<ProbeListPage>(parameters => parameters.Add(page => page.Probe, _probe));
    }

    private static void Rows(IRenderedComponent<ProbeListPage> cut, int count) =>
        cut.WaitForAssertion(() => Assert.HasCount(count, cut.FindAll("li.row")));

    [TestMethod]
    public void WhileTheRequestIsInFlight_OnlyTheSpinnerShows_ThenTheRows()
    {
        _probe.Hold = new TaskCompletionSource();

        var cut = Open();

        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[role=status]")));
        Assert.IsEmpty(cut.FindAll("li.row"));
        Assert.DoesNotContain("No roles", cut.Markup);

        _probe.Hold.SetResult();

        Rows(cut, 2);
        Assert.IsEmpty(cut.FindAll("[role=status]"));
    }

    // Why: the most damaging screen is an empty list that was a failed fetch. The failure has to be visible as
    // a failure, and the way back has to be on the screen rather than a reload.
    [TestMethod]
    public void AFailedRequest_ShowsTheError_AndRetryFetchesAgain()
    {
        _probe.Answer = _ => ("The Orchestrator is unavailable.", null);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("The Orchestrator is unavailable.", cut.Markup));
        Assert.DoesNotContain("No roles", cut.Markup);

        _probe.Answer = _ => (null, new PagedItems<string>(1, ["admin"]));
        cut.Find("button").Click();

        Rows(cut, 1);
        Assert.HasCount(2, _probe.Requests);
    }

    [TestMethod]
    public void NothingDeclared_SaysSo()
    {
        _probe.Answer = _ => (null, PagedItems<string>.Empty);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Contains("No roles yet", cut.Markup));
    }

    // Why: "none yet" under a filter tells somebody the catalogue is empty when it is only narrowed — and the
    // next thing they do is create a duplicate of something that exists.
    [TestMethod]
    public void NothingMatchingAFilter_SaysThatInstead()
    {
        _probe.Answer = _ => (null, PagedItems<string>.Empty);

        var cut = Open("?status=Archived");

        cut.WaitForAssertion(() => Assert.Contains("No roles match", cut.Markup));
        Assert.DoesNotContain("No roles yet", cut.Markup);
    }

    // Why: a loading state takes the table away the moment a read starts. A filter that answers quickly then showed
    // as a blank flash and a new table, as if the whole page had loaded again.
    [TestMethod]
    public void ChangingAFilter_KeepsTheRowsOnScreen_UntilTheNewOnesArrive()
    {
        var cut = Open();
        Rows(cut, 2);
        _probe.Hold = new TaskCompletionSource();
        _probe.Answer = _ => (null, new PagedItems<string>(1, ["admin"]));

        cut.InvokeAsync(() => cut.Instance.Filter("Active"));

        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));
        Assert.HasCount(2, cut.FindAll("li.row"));
        Assert.IsEmpty(cut.FindAll("[role=status]"));
        Assert.IsTrue(Activity.Reading, "The bar under the app bar does not show the wait.");

        _probe.Hold.SetResult();

        Rows(cut, 1);
        Assert.IsFalse(Activity.Reading);
    }

    // Why: a page left in the middle of a read never ends it, and the bar would then run over the next page for good.
    [TestMethod]
    public void LeavingThePageMidRead_StopsTheBar()
    {
        _probe.Hold = new TaskCompletionSource();
        var cut = Open();
        cut.WaitForAssertion(() => Assert.IsTrue(Activity.Reading));

        cut.Instance.Dispose();

        Assert.IsFalse(Activity.Reading);
    }

    // Why: a reader clicking through filters starts a read before the last one answers. An older answer that
    // arrived last put rows for the earlier filter under the newer one, and nothing on screen said so.
    [TestMethod]
    public async Task AnOlderReadAnsweringLast_DoesNotReplaceTheNewerRows()
    {
        var cut = Open();
        Rows(cut, 2);
        _probe.Answer = request => (null, request.Status == "Active"
            ? new PagedItems<string>(1, ["admin"])
            : new PagedItems<string>(3, ["old-1", "old-2", "old-3"]));

        var older = _probe.Hold = new TaskCompletionSource();
        await cut.InvokeAsync(() => cut.Instance.Filter("Active"));
        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));

        var newer = _probe.Hold = new TaskCompletionSource();
        await cut.InvokeAsync(() => cut.Instance.Filter("Archived"));
        cut.WaitForAssertion(() => Assert.HasCount(3, _probe.Requests));

        newer.SetResult();
        Rows(cut, 3);

        older.SetResult();
        await cut.InvokeAsync(() => { });
        await cut.InvokeAsync(() => { });

        Assert.HasCount(3, cut.FindAll("li.row"));
        Assert.IsEmpty(cut.FindAll("[role=status]"));
    }

    // Why: after a failure there are no rows to keep, so the next read is a load again, not an update over an error.
    [TestMethod]
    public void AReadAfterAFailure_ShowsTheLoadingState()
    {
        _probe.Answer = _ => ("The Orchestrator is unavailable.", null);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains("The Orchestrator is unavailable.", cut.Markup));

        _probe.Hold = new TaskCompletionSource();
        _probe.Answer = _ => (null, new PagedItems<string>(1, ["admin"]));
        cut.Find("button").Click();

        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[role=status][aria-label=Loading]")));
        Assert.DoesNotContain("The Orchestrator is unavailable.", cut.Markup);

        _probe.Hold.SetResult();
        Rows(cut, 1);
    }

    // Why: so a filtered page is an address. A link someone sends has to open on what they were looking at.
    [TestMethod]
    public void TheFirstRequest_IsWhatTheUrlSays()
    {
        var cut = Open($"?q=adm&status=Active&page=2&after={PageInfos.After(2)}");

        Rows(cut, 2);
        Assert.AreEqual(
            new FetchRequest(Guid.Empty, "adm", new PageInView(2, PageInfos.After(2), null), "Active"),
            _probe.Requests.Single());
        Assert.AreEqual((25, PageInfos.After(2), null, null), cut.Instance.Arguments);
    }

    // Why: a page reached backwards is read with last and before. Read with first, the cursor would open the rows after
    // it, which is the next page, not this one.
    [TestMethod]
    public void APageReachedBackwards_IsReadWithLastAndBefore()
    {
        var cut = Open($"?page=4&before={PageInfos.Before(4)}");

        Rows(cut, 2);
        Assert.AreEqual((null, null, 25, PageInfos.Before(4)), cut.Instance.Arguments);
    }

    // Why: ADR017 — a number alone cannot say which rows it was, so a link with no cursor opens the first page rather
    // than rows the reader never saw under that number.
    [TestMethod]
    public void APageNumberWithoutACursor_IsReadAsTheFirstPage()
    {
        var cut = Open("?page=4");

        Rows(cut, 2);
        Assert.AreEqual(PageInView.First, _probe.Requests.Single().Page);
        Assert.AreEqual((25, null, null, null), cut.Instance.Arguments);
    }

    // Why: ADR017 — keeping page three across a narrower filter shows an empty page of results that exist, and its
    // cursor can name a row the narrower filter does not hold.
    [TestMethod]
    public void ChangingAFilter_ReturnsToTheFirstPage()
    {
        var cut = Open($"?page=3&after={PageInfos.After(3)}");
        Rows(cut, 2);

        cut.InvokeAsync(() => cut.Instance.Filter("Active"));

        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));
        Assert.AreEqual(new FetchRequest(Guid.Empty, null, PageInView.First, "Active"), _probe.Requests[^1]);
        Assert.AreEqual("status=Active", Query);
    }

    [TestMethod]
    public void ChangingTheSearch_ReturnsToTheFirstPage()
    {
        var cut = Open($"?page=3&before={PageInfos.Before(3)}");
        Rows(cut, 2);

        cut.InvokeAsync(() => cut.Instance.Searching("view"));

        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));
        Assert.AreEqual(new FetchRequest(Guid.Empty, "view", PageInView.First, null), _probe.Requests[^1]);
        Assert.AreEqual("q=view", Query);
    }

    [TestMethod]
    public void Paging_IsCarriedInTheUrl_AndPageOneIsTheBareAddress()
    {
        var cut = Open();
        Rows(cut, 2);

        cut.InvokeAsync(() => cut.Instance.GoToPage(new PageLink(2, After: PageInfos.After(2))));
        cut.WaitForAssertion(() => Assert.AreEqual(new PageInView(2, PageInfos.After(2), null), _probe.Requests[^1].Page));
        Assert.AreEqual($"page=2&after={PageInfos.After(2)}", Query);

        cut.InvokeAsync(() => cut.Instance.GoToPage(new PageLink(1)));
        cut.WaitForAssertion(() => Assert.AreEqual(PageInView.First, _probe.Requests[^1].Page));
        Assert.AreEqual(string.Empty, Query);
    }

    // Why: the pager is how a reader pages. A click that changed the rows but not the address would leave a link that
    // opens a different page from the one on screen.
    [TestMethod]
    public void ClickingAPagerLink_WritesItsNumberAndCursorToTheUrl()
    {
        _probe.Answer = _ => (null, PagedItems.From(120, ["admin", "viewer"], PageInfos.Around([], [2, 3, 4, 5]), 25));
        var cut = Open();
        Rows(cut, 2);

        cut.Find("button[aria-label='Page 3']").Click();

        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));
        Assert.AreEqual($"page=3&after={PageInfos.After(3)}", Query);
        Assert.AreEqual(new PageInView(3, PageInfos.After(3), null), _probe.Requests[^1].Page);
    }

    [TestMethod]
    public void ClearingFilters_ClearsSearchFacetsAndPage_InOneRequest()
    {
        var cut = Open($"?q=adm&status=Active&page=2&after={PageInfos.After(2)}");
        Rows(cut, 2);

        cut.InvokeAsync(() => cut.Instance.ClearAll());

        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));
        Assert.AreEqual(new FetchRequest(Guid.Empty, null, PageInView.First, null), _probe.Requests[^1]);
        Assert.AreEqual(string.Empty, Query);
    }

    // Why: a navigation that changes nothing still costs a request, and on a page that re-raises its
    // selection on a timer it was one a second.
    [TestMethod]
    public void SettingWhatIsAlreadySet_FetchesNothing()
    {
        var cut = Open("?status=Active");
        Rows(cut, 2);

        cut.InvokeAsync(() => cut.Instance.Filter("Active"));

        Assert.HasCount(1, _probe.Requests);
    }

    // Why: "New role" is an address like any other dialog — a link can open it, and the back button closes it.
    [TestMethod]
    public void TheCreateDialog_IsAnAddress()
    {
        var cut = Open($"?status=Active&dialog={ProbeListPage.CreateDialog}");

        Rows(cut, 2);
        cut.WaitForAssertion(() => Assert.AreEqual("status=Active", Query));
        Assert.AreSequenceEqual([ProbeListPage.CreateDialog], _probe.DialogsOpened);
    }

    [TestMethod]
    public void OpeningTheCreateDialog_GoesThroughTheUrl_AndFetchesNothing()
    {
        var cut = Open();
        Rows(cut, 2);

        cut.InvokeAsync(() => cut.Instance.Open(ProbeListPage.CreateDialog));

        cut.WaitForAssertion(() => Assert.HasCount(1, _probe.DialogsOpened));
        Assert.HasCount(1, _probe.Requests);
    }

    // Why: the dialog's outcome and its closing are one navigation. As two, the close is built from an address
    // the browser has not updated yet, and writes the old one back — a range applied and then lost.
    [TestMethod]
    public void WhatADialogSets_StaysInTheUrl_AsTheDialogLeavesIt()
    {
        var cut = Open($"?dialog={ProbeListPage.PickDialog}");

        cut.WaitForAssertion(() => Assert.AreEqual("status=Archived", Query));
        Assert.AreSequenceEqual([ProbeListPage.PickDialog], _probe.DialogsOpened);
    }

    // Why: "New role" is offered only to someone who may create one; the link must not offer it to anyone else.
    [TestMethod]
    public void TheCreateDialog_OpensNothing_ForAReaderWithoutItsPermission()
    {
        Holding(PermissionNames.OrganizationRolesRead);

        var cut = Open($"?dialog={ProbeListPage.CreateDialog}");

        Rows(cut, 2);
        cut.WaitForAssertion(() => Assert.AreEqual(string.Empty, Query));
        Assert.IsEmpty(_probe.DialogsOpened);
    }

    // ── Keeping up ──

    // Why: a list cannot learn from the rows it shows that a row arrived; the type is what tells it. Followed
    // only for a reader who may read the type, decided from the circuit's own claims before anything is
    // delivered — a reader without the read has no such list to keep up anyway.
    [TestMethod]
    public void TheList_FollowsItsType_ForAReaderWhoMayReadIt()
    {
        Holding(PermissionNames.OrganizationRolesRead);

        var cut = Open();
        Rows(cut, 2);

        cut.WaitForAssertion(() => Assert.Contains(ActivityKey.Type("role"), ActivityHub.Followed));
    }

    [TestMethod]
    public void TheList_FollowsNoType_ForAReaderWhoMayNot()
    {
        var cut = Open();
        Rows(cut, 2);

        Assert.DoesNotContain(ActivityKey.Type("role"), ActivityHub.Followed);
    }
}
