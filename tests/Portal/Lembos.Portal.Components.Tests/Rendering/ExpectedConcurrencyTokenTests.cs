using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Organization.Groups.Dialogs;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Workspace.Specs.Dialogs;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A sheet sends the version it was opened on, so a save made against what somebody else has since changed is
/// refused rather than written over their change — and says so (ADR008, ADR013).
/// </summary>
[TestClass]
public class ExpectedConcurrencyTokenTests : PortalTestContext
{
    private static readonly Guid RoleId = Guid.Parse("0198a0e4-0000-7000-8000-000000000001");

    private readonly Probe<ProbeEntity> _probe = new();

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private const string Stale = "Changed since you read it; re-read and try again.";

    private void RenderProviders()
    {
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
    }

    private IRenderedComponent<ProbeDetailPage> OpenPageAt(long version)
    {
        _probe.Answer = _ => (null, new ProbeEntity("Maintainer", new ProbeAudit(version)));
        RenderProviders();

        Navigation.NavigateTo($"organization/roles/{RoleId}");
        var cut = Render<ProbeDetailPage>(parameters => parameters
            .Add(page => page.Probe, _probe)
            .Add(page => page.Id, RoleId));

        cut.WaitForAssertion(() => Assert.AreEqual("Maintainer", cut.Find("h1").TextContent));
        return cut;
    }

    private Task Click(string label) =>
        _dialogs.FindAll("button").Single(button => button.TextContent.Contains(label)).ClickAsync(new MouseEventArgs());

    // Why: the page keeps up with what it shows, so by the time the person saves, the page may hold a newer
    // version than the one their values were chosen against. Sending the page's would let the save land over the
    // change they never saw; the sheet's is the one that says what they read.
    [TestMethod]
    public async Task ASheetOpenedOnVersionN_SendsN_EvenAfterThePageHasReadNewer()
    {
        // Given — the rename sheet open on version 7.
        var cut = OpenPageAt(7);
        long? sent = -1;
        _ = cut.InvokeAsync(() => cut.Instance.Rename(version =>
        {
            sent = version;
            return Task.FromResult(MutationOutcome.Ok);
        }));
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("button")));

        // When — somebody else's save reaches the page, then the person saves.
        _probe.Answer = _ => (null, new ProbeEntity("Maintainer", new ProbeAudit(8)));
        await cut.InvokeAsync(() => cut.Instance.RefreshQuietly());
        await Click("Rename");

        // Then
        Assert.AreEqual(7L, sent);
    }

    // Why: what the person sees when the server refuses. A refusal shown as a failure, or a sheet that closed on
    // it, would read as a save that broke rather than one that would have overwritten somebody else's.
    [TestMethod]
    public async Task AStaleSave_StaysOpen_AndSaysToReRead()
    {
        var cut = OpenPageAt(7);
        _ = cut.InvokeAsync(() => cut.Instance.Rename(_ =>
            Task.FromResult(new MutationOutcome(false, Stale, "PRECONDITION_FAILED"))));
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("button")));

        await Click("Rename");

        _dialogs.WaitForAssertion(() => Assert.Contains(Stale, _dialogs.Markup));
        Assert.HasCount(1, _dialogs.FindAll(".mud-alert-outlined-warning"));
    }

    // Why: a module's own sheet builds its input itself. The version reaches the wire there too, on the input.
    [TestMethod]
    public async Task AModulesOwnSheet_PutsTheVersionOnTheInput()
    {
        var groupId = Guid.CreateVersion7();

        var input = await RenameGroupOpenedOn(groupId, version: 7, sheetFor: groupId);

        Assert.AreEqual(7L, input.ExpectedConcurrencyToken);
    }

    // Why: a page opens sheets on more than its own entity. Sent with another aggregate's command, the page's
    // version would refuse a save that nobody raced.
    [TestMethod]
    public async Task ASheetOnAnotherEntity_ExpectsNothing()
    {
        var input = await RenameGroupOpenedOn(Guid.CreateVersion7(), version: 7, sheetFor: Guid.CreateVersion7());

        Assert.IsNull(input.ExpectedConcurrencyToken);
    }

    // Why: a table sheet stays open after a save. Still expecting the version it opened on, its second save would
    // be refused as somebody else's when the change that moved it was its own first one.
    [TestMethod]
    public void AfterItsOwnSave_AnOpenSheetExpectsNothing()
    {
        var edited = new EditedEntity();
        var id = Guid.CreateVersion7();

        using (edited.Open(id, 7))
        {
            Assert.AreEqual(7L, edited.ConcurrencyTokenOf(id));

            edited.Saved(id);

            Assert.IsNull(edited.ConcurrencyTokenOf(id));
        }

        using (edited.Open(id, 9))
            Assert.AreEqual(9L, edited.ConcurrencyTokenOf(id));
    }

    // Why: a spec sheet opens from its component's page, which notes the component's version. The spec is another
    // aggregate: sending the component's version would refuse saves nobody raced, and sending none would let one land
    // over a colleague's. The sheet reads the spec itself, and expects what it read.
    [TestMethod]
    public async Task ASpecSheet_ExpectsTheSpecsVersion_NotThePages()
    {
        // Given — the page notes its component at 3; the spec the sheet reads is at 7.
        var componentId = Guid.CreateVersion7();
        var draftId = Guid.CreateVersion7();
        Answers[typeof(IGetSpecAuthoringResult)] = Stub.Of<IGetSpecAuthoringResult>(new
        {
            ComponentSpec = Stub.For<IGetSpecAuthoringResult>("ComponentSpec", new
            {
                Id = Guid.CreateVersion7(),
                Audit = Stub.For<IGetSpecAuthoring_ComponentSpec>("Audit", new { ConcurrencyToken = 7L }),
                Versions = Stub.ListFor<IGetSpecAuthoring_ComponentSpec>("Versions", new
                {
                    Id = draftId,
                    Status = VersionStatus.Draft,
                    BlueprintVersionId = Guid.CreateVersion7()
                })
            })
        });

        RenderProviders();
        using var editing = Services.GetRequiredService<EditedEntity>().Open(componentId, 3);
        var dialogs = Services.GetRequiredService<IDialogService>();
        await _dialogs.InvokeAsync(() => dialogs.ShowAsync<EditSpecBlueprint>("1.1.0 · built against",
            new DialogParameters
            {
                { nameof(SpecDraftSheet.SubjectId), componentId },
                { nameof(SpecDraftSheet.VersionId), draftId }
            }));
        _dialogs.WaitForAssertion(() => Assert.IsFalse(
            _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Save")).HasAttribute("disabled")));

        // When
        await Click("Save");

        // Then
        Assert.AreEqual(7L, Sent.OfType<SetInstanceSpecDraftBlueprintInput>().Single().ExpectedConcurrencyToken);
    }

    private async Task<UpdateGroupNameInput> RenameGroupOpenedOn(Guid pageId, long version, Guid sheetFor)
    {
        RenderProviders();
        using var editing = Services.GetRequiredService<EditedEntity>().Open(pageId, version);

        var dialogs = Services.GetRequiredService<IDialogService>();
        await _dialogs.InvokeAsync(() => dialogs.ShowAsync<RenameGroup>("Rename platform",
            new DialogParameters<RenameGroup>
            {
                { sheet => sheet.Id, sheetFor },
                { sheet => sheet.CurrentName, "platform" }
            }));

        await Click("Rename");

        return Sent.OfType<UpdateGroupNameInput>().Single();
    }
}
