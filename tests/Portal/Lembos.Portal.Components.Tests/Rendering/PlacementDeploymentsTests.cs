using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Workspace.Components.Dialogs;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// What stood at one placement, opened from the component's Distribution tab, and "Roll back to this" on a deployment
/// the server says a rollback may go back to.
/// </summary>
[TestClass]
public sealed class PlacementDeploymentsTests : PortalTestContext
{
    private static readonly Guid InstanceId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a1");
    private static readonly Guid StandingRun = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a2");
    private static readonly Guid EarlierExecution = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a3");
    private static readonly Guid FirstRun = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a4");
    private static readonly Guid RollbackId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a5");
    private static readonly Guid ComponentId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a6");
    private static readonly Guid MadeByWorkflow = Guid.Parse("0198a0e4-0000-7000-8000-0000000000a7");
    private static readonly DateTimeOffset Deployed = new(2026, 11, 8, 9, 0, 0, TimeSpan.Zero);

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;
    private IDialogReference _sheet = null!;

    /// <summary>
    /// Three deployments, newest first: the one that stands; an earlier one, made by a workflow, that a rollback may go
    /// back to; and the first, which ran no build.
    /// </summary>
    private static object Deployments() =>
        Stub.Of<IGetPlacementDeploymentsResult>(new
        {
            WorkloadInstance = Stub.Of<IGetPlacementDeployments_WorkloadInstance>(new
            {
                Id = InstanceId,
                SlotName = "eu-west",
                Deployments = Stub.ListFor<IGetPlacementDeployments_WorkloadInstance>(
                    nameof(IGetPlacementDeployments_WorkloadInstance.Deployments),
                    Deployment(StandingRun, null, "registry/checkout:1.3.0", ending: null, returnable: false),
                    Deployment(null, EarlierExecution, "registry/checkout:1.2.0", DeploymentEnding.Replaced, returnable: true),
                    Deployment(FirstRun, null, coordinate: null, DeploymentEnding.Replaced, returnable: false))
            })
        });

    private static object Deployment(Guid? run, Guid? execution, string? coordinate, DeploymentEnding? ending, bool returnable)
    {
        var artifactId = coordinate is null ? (Guid?)null : Guid.CreateVersion7();

        return new
        {
            RunId = run,
            GroupExecutionId = execution,
            DeployedAt = Deployed,
            ArtifactId = artifactId,
            Artifact = artifactId is { } id
                ? Stub.For<IPlacementDeploymentFields>(nameof(IPlacementDeploymentFields.Artifact), new
                {
                    Id = id,
                    Coordinate = coordinate,
                    Tag = coordinate is { } named ? named[(named.LastIndexOf(':') + 1)..] : null,
                    Digest = "sha256:0123456789abcdef0123456789abcdef"
                })
                : null,
            SpecVersionId = artifactId is null ? (Guid?)null : Guid.CreateVersion7(),
            SpecVersionTag = artifactId is null ? null : "1.0.0",
            MadeBy = execution is { } made
                ? Stub.For<IPlacementDeploymentFields>(nameof(IPlacementDeploymentFields.MadeBy), new
                {
                    Id = made,
                    WorkflowId = MadeByWorkflow,
                    WorkflowType = WorkflowType.Release,
                    Attempt = 2,
                    GroupKey = "prod/eu-west",
                    SubjectType = "component",
                    SubjectId = ComponentId
                })
                : null,
            Ending = ending,
            EndedAt = ending is null ? (DateTimeOffset?)null : Deployed.AddHours(1),
            CanBeReturnedTo = returnable
        };
    }

    private async Task OpenAsync(params string[] permissions)
    {
        Answers[typeof(IGetPlacementDeploymentsResult)] = Deployments();
        await ShowAsync(permissions);

        _dialogs.WaitForAssertion(() => Assert.Contains("1.3.0", _dialogs.Markup));
    }

    private async Task ShowAsync(params string[] permissions)
    {
        Holding(permissions);

        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        var dialogs = Services.GetRequiredService<IDialogService>();

        _sheet = await _dialogs.InvokeAsync(() => dialogs.ShowAsync<PlacementDeployments>(
            "Deployments in northwind/prod · eu-west",
            new DialogParameters<PlacementDeployments> { { sheet => sheet.InstanceId, InstanceId } }));
    }

    private IReadOnlyList<AngleSharp.Dom.IElement> RollBackButtons() =>
        [.. _dialogs.FindAll("button").Where(button => button.TextContent.Trim() == "Roll back to this")];

    /// <summary>
    /// Asks to roll back to the one deployment that offers it, and confirms. Answers the first click, which ends only
    /// once the confirmation has closed.
    /// </summary>
    private async Task<Task> RollBackAsync()
    {
        var asking = RollBackButtons().Single().ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.Contains(
            button => button.TextContent.Trim() == "Roll back", _dialogs.FindAll("button")));
        await _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Roll back").ClickAsync(new MouseEventArgs());

        return asking;
    }

    // Why: the server says which deployments a rollback may go back to. A button on the deployment that stands, or on
    // one that ran no build, would only lead to a refusal.
    [TestMethod]
    public async Task OnlyADeploymentTheServerMayReturnTo_OffersRollBack()
    {
        await OpenAsync(PermissionNames.AutomationWorkflowsRead, PermissionNames.AutomationWorkflowsWrite);

        var offered = RollBackButtons().Single();

        Assert.Contains("1.2.0", offered.Closest("tr")!.TextContent);
        Assert.Contains("Stands now", _dialogs.Markup);
    }

    // Why: a deployment is recognised by the artifact and the spec version it ran, as the Distribution tab names a
    // placement, and the work that made it is where its plan and log are. Its whole coordinate in the cell made the sheet
    // scroll sideways, and "a workflow" said nothing a reader could open.
    [TestMethod]
    public async Task ADeployment_IsNamedByItsArtifactAndSpec_AndOpensTheWorkThatMadeIt()
    {
        await OpenAsync(PermissionNames.AutomationWorkflowsRead);

        var earlier = _dialogs.FindAll("tr").Single(row => row.TextContent.Contains("1.2.0"));
        var artifact = earlier.QuerySelector("a[title]")!;
        var madeBy = earlier.QuerySelectorAll("a").Single(link => link.TextContent.Contains("Release"));

        Assert.AreEqual("registry/checkout:1.2.0", artifact.GetAttribute("title"));
        Assert.AreEqual("1.2.0", artifact.TextContent.Trim());
        Assert.Contains("spec 1.0.0", earlier.TextContent);
        Assert.AreEqual("Release, attempt 2", madeBy.TextContent.Trim());
        var href = madeBy.GetAttribute("href") ?? string.Empty;
        Assert.Contains($"workflow={MadeByWorkflow}", href);
        Assert.Contains("group=prod%2Feu-west", href);
        Assert.Contains("none", _dialogs.FindAll("tr").Last().TextContent);
    }

    // Why: a placement torn down since the link was made is not one where nothing was deployed. Said as "nothing
    // deployed yet", the stale link would read as a slot nobody released into.
    [TestMethod]
    public async Task APlacementThatIsGone_SaysSo()
    {
        await ShowAsync(PermissionNames.AutomationWorkflowsRead);

        _dialogs.WaitForAssertion(() => Assert.Contains("No such placement", _dialogs.Markup));
        Assert.DoesNotContain("Nothing deployed yet", _dialogs.Markup);
    }

    // Why: asking for a rollback needs automation:workflows:write. Offered to a reader without it, the button is a refusal.
    [TestMethod]
    public async Task AReaderWhoMayNotAskForRuns_IsNotOfferedRollBack()
    {
        await OpenAsync(PermissionNames.AutomationWorkflowsRead);

        Assert.IsEmpty(RollBackButtons());
    }

    // Why: the server names the deployment by what made it, a run or a group execution. Sent with anything else, the
    // rollback would return to a deployment nobody chose. The sheet closes with the workflow, which the page opens.
    [TestMethod]
    public async Task RollingBack_NamesThePlacementAndWhatMadeTheDeployment_AndClosesWithTheWorkflow()
    {
        Answers[typeof(IRollBackToDeploymentResult)] = Stub.Of<IRollBackToDeploymentResult>(new
        {
            RollBackToDeployment = Stub.For<IRollBackToDeploymentResult>(
                nameof(IRollBackToDeploymentResult.RollBackToDeployment), new
                {
                    Workflow = Stub.ForNested<IRollBackToDeploymentResult>(
                        nameof(IRollBackToDeploymentResult.RollBackToDeployment), "Workflow", new { Id = RollbackId })
                })
        });
        await OpenAsync(PermissionNames.AutomationWorkflowsRead, PermissionNames.AutomationWorkflowsWrite);

        await await RollBackAsync();

        var sent = Sent.OfType<RollBackToDeploymentInput>().Single();
        Assert.AreEqual(InstanceId, sent.InstanceId);
        Assert.AreEqual(EarlierExecution, sent.MadeById);

        var result = await _sheet.Result;
        Assert.IsNotNull(result);
        Assert.IsFalse(result.Canceled);
        Assert.AreEqual(RollbackId, result.Data);
    }

    // Why: a refusal is the server's answer, and the person needs its reason. A sheet that closed on it would read as a
    // rollback that started.
    [TestMethod]
    public async Task ARefusedRollback_ShowsTheServersMessage_AndTheSheetStaysOpen()
    {
        Refusals[typeof(IRollBackToDeploymentResult)] = "Releases are suspended into northwind/prod.";
        await OpenAsync(PermissionNames.AutomationWorkflowsRead, PermissionNames.AutomationWorkflowsWrite);

        _ = await RollBackAsync();

        _dialogs.WaitForAssertion(() => Assert.Contains("Releases are suspended into northwind/prod.", _dialogs.Markup));
        Assert.IsFalse(_sheet.Result.IsCompleted);
    }
}
