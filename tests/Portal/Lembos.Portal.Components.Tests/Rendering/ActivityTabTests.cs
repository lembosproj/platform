using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A subject's Activity: a row per workflow, with the server's title, counts and status, and one workflow's details
/// opened from its row, beside the rows or in their place.
/// </summary>
[TestClass]
public sealed class ActivityTabTests : PortalTestContext
{
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly Guid WorkflowId = Guid.CreateVersion7();

    private static readonly IReadOnlyList<ActivityKind> Kinds =
    [
        new("releases", "Releases", [WorkflowType.Release])
    ];

    [TestInitialize]
    public void OneUpdate()
    {
        Answers[typeof(IGetActivityResult)] = Stub.Of<IGetActivityResult>(new
        {
            ActivityCounts = Stub.For<IGetActivityResult>(nameof(IGetActivityResult.ActivityCounts), new
            {
                Total = 14,
                ByType = Stub.ListFor<IActivityCountsFields>(nameof(IActivityCountsFields.ByType),
                    new { Type = WorkflowType.Provision, Count = 5 },
                    new { Type = WorkflowType.Release, Count = 9 })
            }),
            Activity = Stub.For<IGetActivityResult>(nameof(IGetActivityResult.Activity), new
            {
                TotalCount = 1,
                Items = Stub.ListFor<IGetActivity_Activity>(nameof(IGetActivity_Activity.Items), new
                {
                    Id = WorkflowId,
                    Type = WorkflowType.Provision,
                    Title = "Apply v8",
                    Status = AttemptStatus.Running,
                    Attempt = 2,
                    VersionId = (Guid?)Guid.CreateVersion7(),
                    StartedBy = Stub.For<IActivityRowFields>(nameof(IActivityRowFields.StartedBy), new { Name = "Alex" }),
                    CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-3),
                    Changes = Stub.For<IActivityRowFields>(nameof(IActivityRowFields.Changes),
                        new { Add = 1, Change = 2, Destroy = 0, IsComplete = true }),
                    WaitingOn = Stub.For<IActivityRowFields>(nameof(IActivityRowFields.WaitingOn),
                        new { GroupKey = "slot-eu", StepKey = "policy", Type = WorkflowStepType.EvaluatePolicy, Reason = "Waiting for 1 approver." })
                })
            })
        });
    }

    private IRenderedComponent<ActivityTab> Tab()
    {
        Render<MudPopoverProvider>();

        return Render<ActivityTab>(parameters => parameters
            .Add(tab => tab.SubjectId, SubjectId)
            .Add(tab => tab.Kinds, Kinds)
            .Add(tab => tab.DefaultLabel, "All"));
    }

    // Why: a row is how a reader decides which work to open. What it is, who started it and how, what it changes, its
    // attempt and how it stands in words are the server's facts, and a row that left one out would send the reader in.
    [TestMethod]
    public void ARow_SaysWhatTheWorkIs_WhoStartedIt_WhatItChanges_AndHowItStands()
    {
        var cut = Tab();

        cut.WaitForAssertion(() => Assert.Contains("Apply v8", cut.Find(".activity-row").TextContent));
        var row = cut.Find(".activity-row");
        Assert.AreEqual("apply", row.QuerySelector(".activity-row-chip")!.TextContent);
        Assert.Contains("Published by Alex", row.TextContent);
        Assert.Contains("attempt 2", row.TextContent);
        Assert.Contains("+1", row.TextContent);
        Assert.Contains("~2", row.TextContent);
        Assert.Contains("Approval needed", row.QuerySelector(".activity-row-status")!.TextContent);
        Assert.Contains($"workflow={WorkflowId}", row.QuerySelector("a.activity-row-title")!.GetAttribute("href")!);
    }

    // Why: each kind says how many workflows it holds, counted by the server over all of them. Counted from the rows
    // on screen, a kind would say 25 where there are 40.
    [TestMethod]
    public void TheKinds_SayHowManyEachHolds_AndTheAddressSaysWhichIsShown()
    {
        var cut = Tab();

        cut.WaitForAssertion(() => Assert.Contains("All 14", Normalised(cut.Find(".activity-kind-on").TextContent)));
        Assert.Contains("Releases 9", Normalised(cut.FindAll(".activity-kind").Last().TextContent));

        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter(WorkflowLinks.TypeParam, "releases"));

        cut.WaitForAssertion(() => Assert.Contains("Releases", cut.Find(".activity-kind-on").TextContent));
    }

    // Why: a preview is worth its time only if the update that follows plans what it showed. An update's row says whether
    // it did, so a reader sees which update to look into without opening each one.
    [TestMethod]
    public void AnUpdatesRow_SaysWhetherItPlannedWhatItsPreviewDid()
    {
        // Given
        Answers[typeof(IGetPreviewComparisonsResult)] = Stub.Of<IGetPreviewComparisonsResult>(new
        {
            PreviewComparisons = Stub.ListFor<IGetPreviewComparisonsResult>(nameof(IGetPreviewComparisonsResult.PreviewComparisons),
                new
                {
                    PreviewId = Guid.CreateVersion7(),
                    UpdateId = WorkflowId,
                    Matches = (bool?)false,
                    Levels = Stub.ListFor<IPreviewComparisonFields>(nameof(IPreviewComparisonFields.Levels))
                })
        });

        // When
        var cut = Tab();

        // Then
        cut.WaitForAssertion(() => Assert.Contains("differs from its preview", cut.Find(".activity-row").TextContent));
        Assert.Contains("activity-tone-warning", cut.FindAll(".activity-row-facts").Single().ClassName!);
    }

    private static string Normalised(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Why: opened, the workflow sits beside the rows on a wide and tall screen and is a sheet over them on a smaller one.
    // The close button, the backdrop and Escape (which follows the close button) are what return a reader to the rows, so
    // each leads to the rows without the workflow.
    [TestMethod]
    public void AWorkflowOpenedFromTheAddress_IsDrawnBesideTheRows_WithAWayBack()
    {
        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter(WorkflowLinks.WorkflowParam, WorkflowId.ToString()));

        var cut = Tab();

        cut.WaitForAssertion(() => Assert.IsNotNull(cut.Find(".activity.activity-split")));
        Assert.AreEqual("true", cut.Find("a.activity-row-title").GetAttribute("aria-current"));
        Assert.DoesNotContain("workflow=", cut.Find(".activity-close a[data-sheet-close]").GetAttribute("href")!);
        Assert.DoesNotContain("workflow=", cut.Find("a.activity-scrim").GetAttribute("href")!);
        Assert.IsTrue(cut.Find(".activity-detail").HasAttribute("data-sheet"));
    }

    // Why: MudTabs draws a tab afresh each time it is picked, so a sheet that slid in whenever it was drawn slid in from
    // the side again at every change of tab. It slides in only when the reader opens it with the tab on screen.
    [TestMethod]
    public void AWorkflowsSheet_SlidesInOnlyWhenOpenedWithTheTabOnScreen()
    {
        var withWorkflow = Navigation.GetUriWithQueryParameter(WorkflowLinks.WorkflowParam, WorkflowId.ToString());
        Navigation.NavigateTo(withWorkflow);

        var cut = Tab();

        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll(".activity-detail")));
        Assert.IsFalse(cut.Find(".activity-detail").ClassList.Contains("activity-detail-slides"));

        Navigation.NavigateTo(Navigation.GetUriWithQueryParameter(WorkflowLinks.WorkflowParam, (string?)null));
        cut.WaitForAssertion(() => Assert.IsEmpty(cut.FindAll(".activity-detail")));
        Navigation.NavigateTo(withWorkflow);

        cut.WaitForAssertion(() => Assert.IsTrue(cut.Find(".activity-detail").ClassList.Contains("activity-detail-slides")));
    }
}
