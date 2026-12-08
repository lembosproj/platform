using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The sheet that tears an environment down: a teardown workflow that drains every slot and waits for each to empty,
/// asked for with a reason and confirmed by the environment's name.
/// </summary>
[TestClass]
public sealed class TeardownEnvironmentDialogTests : PortalTestContext
{
    private static readonly Guid EnvironmentId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e1");

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private async Task OpenAsync(Action<Guid>? onMade = null)
    {
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
        var dialogs = Services.GetRequiredService<IDialogService>();

        await _dialogs.InvokeAsync(() => dialogs.ShowAsync<TeardownEnvironmentDialog>("Tear down northwind/prod?",
            new DialogParameters<TeardownEnvironmentDialog>
            {
                { sheet => sheet.EnvironmentId, EnvironmentId },
                { sheet => sheet.QualifiedName, "northwind/prod" },
                { sheet => sheet.Slots, (IReadOnlyList<string>)["eu-west", "us-east"] },
                { sheet => sheet.OnMade, onMade }
            }));

        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("textarea")));
    }

    private AngleSharp.Dom.IElement TearDown =>
        _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Tear down environment");

    // Why: the server keeps the reason on the workflow and asks for one. Sent without it, or untrimmed, the teardown
    // would be refused or carry the spaces typed; sent before the name is typed, nobody confirmed it.
    [TestMethod]
    public async Task TearingDown_NeedsAReasonAndTheName_AndSendsTheTrimmedReason()
    {
        var made = Guid.CreateVersion7();
        Answers[typeof(ITearDownEnvironmentResult)] = Stub.Of<ITearDownEnvironmentResult>(new
        {
            TearDownEnvironment = Stub.Of<ITearDownEnvironment_TearDownEnvironment>(new
            {
                Workflow = Stub.ForNested<ITearDownEnvironmentResult>("TearDownEnvironment", "Workflow", new { Id = made })
            })
        });
        Guid? opened = null;
        await OpenAsync(id => opened = id);

        await _dialogs.FindAll("input").Last().InputAsync(new ChangeEventArgs { Value = "northwind/prod" });
        Assert.IsTrue(TearDown.HasAttribute("disabled"));

        await _dialogs.Find("textarea").InputAsync(new ChangeEventArgs { Value = "  The region is closing.  " });
        await TearDown.ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<TearDownEnvironmentInput>()));
        var sent = Sent.OfType<TearDownEnvironmentInput>().Single();
        Assert.AreEqual(EnvironmentId, sent.Id);
        Assert.AreEqual("The region is closing.", sent.Reason);
        Assert.AreEqual(made, opened);
    }

    // Why: the teardown no longer refuses while something is placed: it drains every slot and waits. A sheet that still
    // listed what stands as a refusal would stop a teardown the server accepts.
    [TestMethod]
    public async Task ItSays_EverySlotDrains_AndTheTeardownWaitsForWhatStands()
    {
        await OpenAsync();

        var content = _dialogs.Find(".mud-dialog-content").TextContent;
        Assert.Contains("Every slot drains", content);
        Assert.Contains("It waits for what stands in each slot to leave.", content);
        Assert.Contains("tears down the foundation", content);
        Assert.IsEmpty(_dialogs.FindAll(".mud-alert"));
    }
}
