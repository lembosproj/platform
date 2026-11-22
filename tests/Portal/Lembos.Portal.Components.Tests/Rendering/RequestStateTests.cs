using Bunit;
using Lembos.Components.Layout;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The four facts a request can be — loading, failed, empty, content — and that they never look alike.
/// </summary>
/// <remarks>
/// ADR017's first rule, held by one component. If these branches ever blur, every page that renders through it
/// can show an empty list for a failed fetch, which on a control plane reads as "nothing is deployed".
/// </remarks>
[TestClass]
public class RequestStateTests : PortalTestContext
{
    private IRenderedComponent<RequestState> Show(
        bool busy = false, string? error = null, bool empty = false, EventCallback? retry = null) =>
        Render<RequestState>(parameters => parameters
            .Add(state => state.Busy, busy)
            .Add(state => state.Error, error)
            .Add(state => state.IsEmpty, empty)
            .Add(state => state.EmptyTitle, "Nothing here yet")
            .Add(state => state.OnRetry, retry ?? default)
            .AddChildContent("<p id=\"content\">rows</p>"));

    [TestMethod]
    public void Busy_ShowsOnlyTheSpinner()
    {
        var cut = Show(busy: true, error: "refused", empty: true);

        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[role=status] .mud-progress-circular")));
        Assert.HasCount(1, cut.FindAll("[role=status]"));
        Assert.DoesNotContain("refused", cut.Markup);
        Assert.DoesNotContain("Nothing here yet", cut.Markup);
        Assert.IsEmpty(cut.FindAll("#content"));
    }

    // Why: a pane given the shape of what is coming must draw that shape, not a spinner in an empty pane, and still say
    // to a screen reader that it is loading.
    [TestMethod]
    public void Busy_WithALoadingView_ShowsItInPlaceOfTheSpinner()
    {
        var cut = Render<RequestState>(parameters => parameters
            .Add(state => state.Busy, true)
            .Add(state => state.BusyContent, (RenderFragment)(builder => builder.AddMarkupContent(0, "<p id=\"outline\"></p>")))
            .AddChildContent("<p id=\"content\">rows</p>"));

        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("[role=status] #outline")));
        Assert.IsEmpty(cut.FindAll(".mud-progress-circular"));
        Assert.IsEmpty(cut.FindAll("#content"));
    }

    // Why: the server's message is written for the reader — a policy's refusal, a field that failed. Replacing
    // it with something generic discards the one part that says what to do next.
    [TestMethod]
    public void Failed_ShowsTheServersMessage_AndNeverTheEmptyState()
    {
        var cut = Show(error: "Policy 'prod-freeze' refuses this.", empty: true);

        Assert.Contains("Policy 'prod-freeze' refuses this.", cut.Markup);
        Assert.DoesNotContain("Nothing here yet", cut.Markup);
        Assert.IsEmpty(cut.FindAll("#content"));
    }

    [TestMethod]
    public void Failed_OffersARetry_ThatRunsTheRequestAgain()
    {
        var retried = 0;
        var cut = Show(error: "timed out", retry: EventCallback.Factory.Create(this, () => retried++));

        cut.Find("button").Click();

        Assert.AreEqual(1, retried);
    }

    // Why: a Retry button with nothing behind it is a control that does nothing when pressed.
    [TestMethod]
    public void Failed_WithNothingToRetry_OffersNoButton()
    {
        var cut = Show(error: "timed out");

        Assert.IsEmpty(cut.FindAll("button"));
    }

    [TestMethod]
    public void Empty_ShowsTheEmptyState_NotTheContent()
    {
        var cut = Show(empty: true);

        Assert.Contains("Nothing here yet", cut.Markup);
        Assert.IsEmpty(cut.FindAll("#content"));
    }

    [TestMethod]
    public void Succeeded_ShowsTheContent()
    {
        var cut = Show();

        Assert.HasCount(1, cut.FindAll("#content"));
        Assert.IsEmpty(cut.FindAll("[role=status]"));
    }
}
