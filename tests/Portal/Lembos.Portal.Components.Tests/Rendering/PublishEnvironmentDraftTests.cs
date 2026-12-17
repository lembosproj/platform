using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;
using Lembos.Portal.Components.Platform.Environments.Dialogs;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// An environment draft's publish sheet: a row per level with what publishing does there, the draft's preview against
/// the live account beside each level it plans, and what each planned once it has.
/// </summary>
[TestClass]
public sealed class PublishEnvironmentDraftTests : PortalTestContext
{
    private static readonly Guid EnvironmentId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e1");
    private static readonly Guid VersionId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e2");
    private static readonly Guid WorkflowId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e3");

    private IRenderedComponent<MudDialogProvider> _provider = null!;

    /// <summary>A draft that changes slot eu-west, built, and leaves the foundation as it is.</summary>
    /// <param name="stale">A preview that planned before the environment changed, and no level left to plan again.</param>
    /// <param name="tornDown">The environment is torn down: publishing builds nothing, and Publish and rebuild is offered.</param>
    private void Impact(bool previewed = false, bool standingFinding = false, bool stale = false, bool tornDown = false)
    {
        Answers[typeof(IGetEnvironmentVersionImpactResult)] = Stub.Of<IGetEnvironmentVersionImpactResult>(new
        {
            EnvironmentVersionImpact = Stub.For<IGetEnvironmentVersionImpactResult>(
                nameof(IGetEnvironmentVersionImpactResult.EnvironmentVersionImpact), new
                {
                    VersionTag = "1.1.0",
                    ComparedToVersionTag = "1.0.0",
                    HasChanges = true,
                    Findings = standingFinding
                        ? Stub.ListFor<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                            nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.Findings), new
                            {
                                Area = "slots",
                                Severity = ImpactSeverity.Caution,
                                Headline = "These slots resolve to 2 separate landing zones",
                                Detail = "Each landing zone is a real cluster.",
                                AlsoInForce = true
                            })
                        : Stub.ListFor<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                            nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.Findings)),
                    Foundation = Stub.For<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                        nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.Foundation), new
                        {
                            Consequence = LevelConsequence.Unchanged,
                            Detail = "Built from the same blueprint version, targets and values.",
                            IsRealised = true
                        }),
                    Slots = Stub.ListFor<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                        nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.Slots), new
                        {
                            SlotName = "eu-west",
                            Consequence = LevelConsequence.Reconfigured,
                            Detail = "Its region input changes.",
                            IsRealised = true
                        }),
                    PreviewLevels = stale || tornDown
                        ? Stub.ListFor<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                            nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.PreviewLevels))
                        : Stub.ListFor<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                            nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.PreviewLevels), new
                            {
                                InstanceType = InstanceType.Slot,
                                SlotName = "eu-west"
                            }),
                    Rebuild = tornDown
                        ? Stub.For<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                            nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.Rebuild), new
                            {
                                SlotNames = new[] { "eu-west" },
                                Refusal = (string?)null
                            })
                        : null,
                    Preview = stale
                        ? Stub.For<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                            nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.Preview), new
                            {
                                WorkflowId,
                                IsCurrent = false,
                                IsPlanning = false,
                                StaleSince = (DateTimeOffset?)DateTimeOffset.UtcNow.AddHours(-1),
                                StaleReason = "The foundation was torn down after this preview started to plan."
                            })
                    : previewed
                        ? Stub.For<IGetEnvironmentVersionImpact_EnvironmentVersionImpact>(
                            nameof(IGetEnvironmentVersionImpact_EnvironmentVersionImpact.Preview), new
                            {
                                WorkflowId,
                                IsCurrent = true,
                                IsPlanning = false
                            })
                        : null
                })
        });

        // What the request answers is the preview workflow that plans.
        Answers[typeof(IPreviewDraftVersionResult)] = Stub.Of<IPreviewDraftVersionResult>(new
        {
            PreviewDraftVersion = Stub.For<IPreviewDraftVersionResult>(
                nameof(IPreviewDraftVersionResult.PreviewDraftVersion), new
                {
                    Workflow = Stub.ForNested<IPreviewDraftVersionResult>(
                        nameof(IPreviewDraftVersionResult.PreviewDraftVersion), "Workflow", new
                        {
                            Id = WorkflowId,
                            Status = (AttemptStatus?)AttemptStatus.Running
                        })
                })
        });
    }

    /// <summary>The preview, with its one group at slot eu-west: planning, or planned with one change.</summary>
    private void Preview(AttemptStatus status)
    {
        var planned = status == AttemptStatus.Succeeded;

        Answers[typeof(IGetWorkflowDetailsResult)] = Stub.Of<IGetWorkflowDetailsResult>(new
        {
            Workflow = Stub.For<IGetWorkflowDetailsResult>(nameof(IGetWorkflowDetailsResult.Workflow), new
            {
                Id = WorkflowId,
                Type = WorkflowType.DraftVersionPreview,
                Title = "Preview of 1.1.0",
                Status = (AttemptStatus?)status,
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
                EndedAt = planned ? (DateTimeOffset?)DateTimeOffset.UtcNow.AddMinutes(-1) : null,
                Groups = PreviewGroups(new { Key = "eu-west", Label = "Plan eu-west", Type = StepGroupType.Preview, InstanceType = InstanceType.Slot, SlotName = "eu-west" }),
                Executions = Stub.ListFor<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.Executions), new
                {
                    Id = Guid.CreateVersion7(),
                    GroupKey = "eu-west",
                    Status = planned ? StepStatus.Succeeded : StepStatus.Running,
                    Changes = planned
                        ? Stub.For<IWorkflowExecutionFields>(nameof(IWorkflowExecutionFields.Changes),
                            new { Add = 0, Change = 1, Destroy = 0, IsComplete = true })
                        : null,
                    Steps = Stub.ListFor<IWorkflowExecutionFields>(nameof(IWorkflowExecutionFields.Steps), new
                    {
                        Id = Guid.CreateVersion7(),
                        StepKey = "plan",
                        Type = WorkflowStepType.Plan,
                        Status = planned ? StepStatus.Succeeded : StepStatus.Running
                    })
                })
            })
        });
    }

    /// <summary>
    /// The groups of a preview, each of the generated type a preview step group is read as: found by what it is, since the
    /// generator names it after whichever operation it reads first.
    /// </summary>
    private static Array PreviewGroups(params object[] groups)
    {
        var element = typeof(IWorkflowDetailFields).GetProperty(nameof(IWorkflowDetailFields.Groups))!.PropertyType.GetGenericArguments()[0];
        var preview = element.Assembly.GetTypes().Single(type =>
            type.IsInterface && type != element && element.IsAssignableFrom(type)
            && typeof(IInstanceStepGroupFields).IsAssignableFrom(type)
            && type.Name.EndsWith("_PreviewStepGroup", StringComparison.Ordinal));

        var list = Array.CreateInstance(element, groups.Length);

        for (var index = 0; index < groups.Length; index++)
            list.SetValue(typeof(Stub).GetMethod(nameof(Stub.Of))!.MakeGenericMethod(preview).Invoke(null, [groups[index]]), index);

        return list;
    }

    private async Task OpenAsync()
    {
        Render<MudPopoverProvider>();
        _provider = Render<MudDialogProvider>();

        var dialogs = Services.GetRequiredService<IDialogService>();

        await _provider.InvokeAsync(() => dialogs.ShowAsync<PublishEnvironmentDraft>("Publish 1.1.0?", new DialogParameters
        {
            { nameof(PublishEnvironmentDraft.EnvironmentId), EnvironmentId },
            { nameof(PublishEnvironmentDraft.VersionId), VersionId },
            { nameof(PublishEnvironmentDraft.VersionTag), "1.1.0" }
        }));
    }

    private AngleSharp.Dom.IElement Button(string text) =>
        _provider.FindAll("button").Single(button => button.TextContent.Contains(text, StringComparison.Ordinal));

    // Why: a preview is worth reading before publishing, and asking for it was a button a publisher could pass by. The
    // sheet asks as it opens where something built would change, and publishing waits while it plans: the draft is held
    // meanwhile, and a version published under a running preview is one nobody saw planned.
    [TestMethod]
    public async Task OpeningTheSheet_AsksForAPreviewOfWhatIsBuilt_AndPublishingWaitsWhileItPlans()
    {
        // Given
        Holding(PermissionNames.AutomationWorkflowsWrite, PermissionNames.DeliveryEnvironmentsWrite);
        Impact();
        Preview(AttemptStatus.Running);

        // When
        await OpenAsync();

        // Then
        _provider.WaitForAssertion(() => Assert.Contains("Cancel preview", _provider.Markup));
        var asked = Sent.OfType<PreviewDraftVersionInput>().Single();
        Assert.AreEqual((EnvironmentId, VersionId), (asked.EnvironmentId, asked.VersionId));
        Assert.IsTrue(Button("Publish 1.1.0").HasAttribute("disabled"));
        var rows = _provider.FindAll(".pub-levels tbody tr");
        Assert.AreSequenceEqual(["Foundation", "eu-west"], [.. rows.Select(row => row.QuerySelector(".pub-level")!.TextContent.Trim())]);
        Assert.Contains("planning", rows[1].TextContent);
    }

    // Why: the sheet shows the preview that still answers for the draft rather than planning it again, and once a level has
    // planned, what it would change is read in the sheet. Opened from it, the preview's own page closes the sheet first,
    // or the sheet stayed open over the preview it pointed at.
    [TestMethod]
    public async Task APlannedPreview_IsShownAgain_WithWhatEachLevelChanges_AndOpensInActivity()
    {
        // Given
        Holding(PermissionNames.AutomationWorkflowsWrite, PermissionNames.DeliveryEnvironmentsWrite);
        Impact(previewed: true);
        Preview(AttemptStatus.Succeeded);

        // When
        await OpenAsync();

        // Then
        _provider.WaitForAssertion(() => Assert.Contains("Planned against the live account", _provider.Markup));
        Assert.IsEmpty(Sent.OfType<PreviewDraftVersionInput>());
        Assert.IsFalse(Button("Publish 1.1.0").HasAttribute("disabled"));
        Assert.Contains("~1", _provider.FindAll(".pub-levels tbody tr")[1].TextContent);
        Assert.Contains("Slot eu-west", _provider.Find(".pub-changes").TextContent);

        Button("Open in Activity").Click();

        var uri = Services.GetRequiredService<NavigationManager>().Uri;
        Assert.EndsWith(EnvironmentLinks.Workflow(EnvironmentId, WorkflowId), uri);
        Assert.Contains($"tab={TabKeys.Activity}", uri);
        _provider.WaitForAssertion(() => Assert.DoesNotContain("Open in Activity", _provider.Markup));
    }

    // Why: a warning the version in force holds too is no news of this publish. Drawn as loudly as a new one, it taught a
    // publisher to read past the warnings.
    [TestMethod]
    public async Task AWarningTheVersionInForceHoldsToo_IsSaidQuietly()
    {
        // Given
        Impact(standingFinding: true);
        Preview(AttemptStatus.Succeeded);

        // When
        await OpenAsync();

        // Then
        _provider.WaitForAssertion(() => Assert.Contains("Also true of 1.0.0", _provider.Markup));
        Assert.IsEmpty(_provider.FindAll(".mud-alert"));
        Assert.Contains("These slots resolve to 2 separate landing zones", _provider.Find(".pub-standing").TextContent);
    }

    // Why: in the AKS test the publish sheet showed a preview planned before the teardown as the plan the publish would
    // run. A stale preview is never shown as that plan: the sheet says it went stale, when and why, and opens nothing.
    [TestMethod]
    public async Task AStalePreview_IsSaidToBeStale_AndNotShownAsThePlan()
    {
        // Given
        Holding(PermissionNames.AutomationWorkflowsWrite, PermissionNames.DeliveryEnvironmentsWrite);
        Impact(stale: true);
        Preview(AttemptStatus.Succeeded);

        // When
        await OpenAsync();

        // Then
        _provider.WaitForAssertion(() => Assert.Contains("The last preview went stale", _provider.Markup));
        Assert.Contains("The foundation was torn down after this preview started to plan.", _provider.Find(".pub-stale").TextContent);
        Assert.DoesNotContain("Planned against the live account", _provider.Markup);
        Assert.IsEmpty(_provider.FindAll(".pub-changes"));
    }

    // Why: over a torn-down environment a publish alone builds nothing, by design (ADR012), and is rarely what the reader
    // wants. Publish and rebuild is the sheet's main act and sends one request that also asks for the rebuild; publishing
    // alone stays, quietly, for a version brought into force while the environment stays down.
    [TestMethod]
    public async Task OverATornDownEnvironment_PublishAndRebuild_LeadsTheSheet_AndAsksForTheRebuild()
    {
        // Given
        Holding(PermissionNames.AutomationWorkflowsWrite, PermissionNames.DeliveryEnvironmentsWrite);
        Impact(tornDown: true);

        // When
        await OpenAsync();
        _provider.WaitForAssertion(() => Assert.IsFalse(Button("Publish and rebuild").HasAttribute("disabled")));
        Assert.Contains("mud-button-filled", Button("Publish and rebuild").ClassName!);
        Assert.Contains("mud-button-text", Button("Publish without building").ClassName!);
        Assert.IsFalse(_provider.FindAll("button").Any(button => button.TextContent.Contains("Publish 1.1.0", StringComparison.Ordinal)));
        await _provider.InvokeAsync(() => Button("Publish and rebuild").Click());

        // Then
        var sent = Sent.OfType<PublishEnvironmentDraftInput>().Single();
        Assert.AreEqual((EnvironmentId, VersionId, true), (sent.Id, sent.VersionId, sent.Rebuild));
    }
}
