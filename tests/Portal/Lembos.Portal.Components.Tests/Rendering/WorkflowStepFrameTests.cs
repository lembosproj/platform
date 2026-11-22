using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The line a step's frame says first: what it names, linked there, and "More" only where it shows more.
/// </summary>
[TestClass]
public sealed class WorkflowStepFrameTests : PortalTestContext
{
    private const string Waits =
        "Waits for ordering/order-api to be built in slot 'default' of northwind/sandbox: nothing has built it there yet. "
        + "Release ordering/order-api there, or publish a version of checkout/checkout-bff that does not read its outputs.";

    // Why: the notice names what the release waits for, and opening it is the reader's next step. Named as text only,
    // they had to find it by hand.
    [TestMethod]
    public void AWaitNamingItsDependency_LinksItWhereItFirstNamesIt()
    {
        // Given
        var module = JSInterop.SetupModule("./_content/Lembos.Portal.Components/js/portal.js");
        module.Mode = JSRuntimeMode.Loose;

        // When
        var cut = Render<WorkflowStepFrame>(parameters => parameters
            .Add(frame => frame.Label, "Queue")
            .Add(frame => frame.Status, StepStatus.Waiting)
            .Add(frame => frame.Notice, Waits)
            .Add(frame => frame.NoticeTone, "wait")
            .Add(frame => frame.NoticeLink, new NoticeLink("ordering/order-api", "/workspace/components/order-api")));

        // Then
        var link = cut.Find(".wf-step-notice-text a");
        Assert.AreEqual("ordering/order-api", link.TextContent);
        Assert.AreEqual("/workspace/components/order-api", link.GetAttribute("href"));
        Assert.HasCount(1, cut.FindAll(".wf-step-notice-text a"));
        Assert.AreEqual(Waits, cut.Find(".wf-step-notice-text").TextContent);
        module.VerifyInvoke("watchClip");
    }

    // Why: "More" on a line already whole opened nothing new. Whether one line is cut depends on the width, so the script
    // marks it as the page resizes; only an account of several lines offers "More" from the start, since it opens to them
    // as printed.
    [TestMethod]
    public void OnlyANoticeOfSeveralLines_OffersMoreBeforeItIsMeasured()
    {
        // When
        var oneLine = Render<WorkflowStepFrame>(parameters => parameters
            .Add(frame => frame.Label, "Queue")
            .Add(frame => frame.Notice, Waits));
        var account = Render<WorkflowStepFrame>(parameters => parameters
            .Add(frame => frame.Label, "Apply")
            .Add(frame => frame.Notice, "Error: the quota is spent.\n\nError: the image will not pull."));

        // Then
        Assert.IsFalse(oneLine.Find(".wf-step-notice").HasAttribute("data-lines"));
        Assert.IsTrue(account.Find(".wf-step-notice").HasAttribute("data-lines"));
        Assert.AreEqual("More · 2 errors", account.Find(".wf-step-notice-more").TextContent);
    }
}
