using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Environments;
using Lembos.Portal.Components.Platform.Environments.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A slot's state on its panel, and the sheets that change it: a cordon and a drain each carry a reason, which the
/// slot then shows beside its state. A drain is a workflow that holds the slot, and the panel says so.
/// </summary>
[TestClass]
public sealed class SlotStatePanelTests : PortalTestContext
{
    private static readonly Guid EnvironmentId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000f1");
    private static readonly Guid DrainId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000f7");

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private IRenderedComponent<SlotStatePanel> OpenPanel(
        SlotStatus? state = SlotStatus.Schedulable,
        string? reason = null,
        DateTimeOffset? changedAt = null,
        Action<Guid>? onOpenWorkflow = null)
    {
        Holding(PermissionNames.DeliveryEnvironmentsWrite);
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        return Render<SlotStatePanel>(parameters => parameters
            .Add(panel => panel.EnvironmentId, EnvironmentId)
            .Add(panel => panel.SlotName, "eu-west")
            .Add(panel => panel.State, state)
            .Add(panel => panel.StateReason, reason)
            .Add(panel => panel.StateChangedAt, changedAt)
            .Add(panel => panel.OnOpenWorkflow, onOpenWorkflow ?? (_ => { })));
    }

    /// <summary>
    /// The slot's drain plan as the server answers it: nothing standing, and the drain that holds the slot, where one
    /// does, with whether it keeps the slot.
    /// </summary>
    private void AnswerDrainPlan(Guid? holder, bool keepsSlot = false)
    {
        Answers[typeof(IGetSlotDrainPlanResult)] = Stub.Of<IGetSlotDrainPlanResult>(new
        {
            SlotDrainPlan = Stub.Of<IGetSlotDrainPlan_SlotDrainPlan>(new
            {
                SlotName = "eu-west",
                SlotStatus = (SlotStatus?)SlotStatus.Draining,
                IsEmpty = true,
                DrainWorkflowId = holder
            })
        });

        if (holder is not null)
        {
            Answers[typeof(IGetDrainWorkflowResult)] = Stub.Of<IGetDrainWorkflowResult>(new
            {
                DrainWorkflow = Stub.ForShape<IGetDrainWorkflowResult, IDrainWorkflowFields>(
                    nameof(IGetDrainWorkflowResult.DrainWorkflow), new { SlotName = "eu-west", KeepsSlot = keepsSlot })
            });
        }
    }

    private async Task OpenDrainSheetAsync(bool tearsDown = false, Action<Guid>? onMade = null,
        DateTimeOffset? current = null, string? currentReason = null)
    {
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
        var dialogs = Services.GetRequiredService<IDialogService>();

        await _dialogs.InvokeAsync(() => dialogs.ShowAsync<DrainSlotDialog>("Drain 'eu-west'?", new DialogParameters
        {
            { nameof(DrainSlotDialog.EnvironmentId), EnvironmentId },
            { nameof(DrainSlotDialog.SlotName), "eu-west" },
            { nameof(DrainSlotDialog.TearsDown), tearsDown },
            { nameof(DrainSlotDialog.Current), current },
            { nameof(DrainSlotDialog.CurrentReason), currentReason },
            { nameof(DrainSlotDialog.OnMade), onMade }
        }));

        // Read once the sheet has read the slot's plan: until then it shows a skeleton.
        _dialogs.WaitForAssertion(() =>
        {
            Assert.IsNotEmpty(_dialogs.FindAll(".mud-dialog-content"));
            Assert.IsEmpty(_dialogs.FindAll(".mud-skeleton"));
        });
    }

    private AngleSharp.Dom.IElement Button(string label) =>
        _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == label);

    // ── Cordon ──

    // Why: the reason is what the next reader of the slot needs, often during an incident. A sheet that took it and
    // sent the command without it would look like it worked, and the slot would show no reason.
    [TestMethod]
    public async Task Cordoning_SendsTheReasonGiven()
    {
        var cut = OpenPanel();

        await cut.FindAll("button").Single(button => button.TextContent.Trim() == "Cordon").ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("textarea")));
        await _dialogs.Find("textarea").InputAsync(new ChangeEventArgs { Value = "  Node pool upgrade in progress.  " });
        await Button("Cordon").ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<CordonSlotInput>()));
        var cordoned = Sent.OfType<CordonSlotInput>().Single();
        Assert.AreEqual(EnvironmentId, cordoned.Id);
        Assert.AreEqual("eu-west", cordoned.SlotName);
        Assert.AreEqual("Node pool upgrade in progress.", cordoned.Reason);
    }

    // Why: a cordoned slot that does not say why reads as a mistake, and somebody uncordons it.
    [TestMethod]
    public void ACordonedSlot_SaysWhy()
    {
        var cut = OpenPanel(SlotStatus.Cordoned, "Node pool upgrade in progress.", DateTimeOffset.UtcNow.AddHours(-2));

        Assert.Contains("cordoned", cut.Markup);
        Assert.Contains("Node pool upgrade in progress.", cut.Markup);
        Assert.Contains("State changed", cut.Markup);
        Assert.Contains(button => button.TextContent.Trim() == "Uncordon", cut.FindAll("button"));
    }

    // ── A drain that holds the slot ──

    // Why: the server refuses to uncordon a slot a drain holds. A button that is always refused hides the one act that
    // works — cancelling the drain — so the panel offers the drain instead, and says why.
    [TestMethod]
    public async Task WhileADrainHoldsTheSlot_UncordonIsNotOffered_AndTheDrainIsLinked()
    {
        AnswerDrainPlan(DrainId, keepsSlot: true);
        Guid? opened = null;

        var cut = OpenPanel(SlotStatus.Draining, onOpenWorkflow: id => opened = id);

        cut.WaitForAssertion(() => Assert.Contains(button => button.TextContent.Trim() == "Open the drain", cut.FindAll("button")));
        IReadOnlyList<string> buttons = [.. cut.FindAll("button").Select(button => button.TextContent.Trim())];
        Assert.IsFalse(buttons.Contains("Uncordon"));
        Assert.IsFalse(buttons.Contains("Cordon"));
        Assert.IsFalse(buttons.Contains("Drain"));

        var holder = cut.Find(".slot-drain-holder").TextContent;
        Assert.Contains("This slot is draining.", holder);
        Assert.Contains("Once the slot is empty, it is kept.", holder);
        Assert.Contains("Cancel the drain to make the slot schedulable again.", holder);

        await cut.FindAll("button").Single(button => button.TextContent.Trim() == "Open the drain").ClickAsync(new MouseEventArgs());
        Assert.AreEqual(DrainId, opened);
    }

    // Why: a drain that kept its slot has ended, and nothing holds the slot. Uncordon is then the way back, and a panel
    // that still withheld it would leave the slot drained for good.
    [TestMethod]
    public void ADrainedSlotThatNoDrainHolds_OffersUncordon()
    {
        AnswerDrainPlan(holder: null);

        var cut = OpenPanel(SlotStatus.Draining);

        cut.WaitForAssertion(() => Assert.Contains(button => button.TextContent.Trim() == "Uncordon", cut.FindAll("button")));
        Assert.IsEmpty(cut.FindAll(".slot-drain-holder"));
    }

    // ── The drain sheet ──

    // Why: by default a drain tears the slot down once it is empty. A sheet that sent "keep" unless asked would leave a
    // slot standing that its owner meant to remove.
    [TestMethod]
    public async Task ADrain_TearsTheSlotDown_UnlessTheReaderKeepsIt()
    {
        await OpenDrainSheetAsync();

        Assert.Contains("Keep the slot once it is empty", _dialogs.Markup);
        await Button("Drain").ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<DrainSlotInput>()));
        Assert.IsFalse(Sent.OfType<DrainSlotInput>().Single().KeepSlot);
    }

    // Why: keeping the slot is what destroys nothing. A checkbox that was not sent would tear down a slot its owner
    // asked to keep.
    [TestMethod]
    public async Task KeepingTheSlot_SendsKeepSlot_AndOpensTheDrainItMade()
    {
        var made = Guid.CreateVersion7();
        Answers[typeof(IDrainSlotResult)] = Stub.Of<IDrainSlotResult>(new
        {
            DrainSlot = Stub.Of<IDrainSlot_DrainSlot>(new
            {
                Workflow = Stub.ForNested<IDrainSlotResult>("DrainSlot", "Workflow", new { Id = made })
            })
        });
        Guid? opened = null;
        await OpenDrainSheetAsync(onMade: id => opened = id);

        await _dialogs.Find("input[type=checkbox]").ChangeAsync(new ChangeEventArgs { Value = true });
        await Button("Drain").ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<DrainSlotInput>()));
        var sent = Sent.OfType<DrainSlotInput>().Single();
        Assert.IsTrue(sent.KeepSlot);
        Assert.AreEqual(EnvironmentId, sent.Id);
        Assert.AreEqual("eu-west", sent.SlotName);
        Assert.AreEqual(made, opened);
    }

    // Why: a drain sent again while one holds the slot only moves its deadline. A sheet that cleared the reason, or
    // offered "keep" as if it chose, would change what the reader did not ask to change.
    [TestMethod]
    public async Task MovingADeadline_KeepsTheReasonInForce_AndOffersOnlyTheDeadline()
    {
        AnswerDrainPlan(DrainId, keepsSlot: false);
        var opened = false;
        await OpenDrainSheetAsync(onMade: _ => opened = true,
            current: DateTimeOffset.UtcNow.AddDays(7), currentReason: "Moving to eu-north.");

        _dialogs.WaitForAssertion(() => Assert.Contains(button => button.TextContent.Trim() == "Save deadline", _dialogs.FindAll("button")));
        Assert.IsEmpty(_dialogs.FindAll("input[type=checkbox]"));
        Assert.Contains("Once the slot is empty, it is torn down.", _dialogs.Find(".mud-dialog-content").TextContent);

        await Button("Save deadline").ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<DrainSlotInput>()));
        Assert.AreEqual("Moving to eu-north.", Sent.OfType<DrainSlotInput>().Single().Reason);
        Assert.IsFalse(opened);
    }

    // ── The slot's Tear down ──

    // Why: tearing a slot down is a drain that never keeps it, confirmed by the slot's name. Sent before the name is
    // typed, or as a kept drain, it would remove — or keep — a slot nobody confirmed.
    [TestMethod]
    public async Task TearingDown_IsADrainThatDoesNotKeepTheSlot_ConfirmedByItsName()
    {
        await OpenDrainSheetAsync(tearsDown: true);

        Assert.IsEmpty(_dialogs.FindAll("input[type=checkbox]"));
        Assert.IsTrue(Button("Tear down").HasAttribute("disabled"));

        await _dialogs.FindAll("input").Last().InputAsync(new ChangeEventArgs { Value = "eu-west" });
        await Button("Tear down").ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<DrainSlotInput>()));
        Assert.IsFalse(Sent.OfType<DrainSlotInput>().Single().KeepSlot);
    }

    // Why: a drain that keeps the slot holds it, and sending again would only move its deadline. A Tear down that
    // seemed to work would leave the slot standing.
    [TestMethod]
    public async Task TearingDown_IsRefused_WhileADrainThatKeepsTheSlotHoldsIt()
    {
        AnswerDrainPlan(DrainId, keepsSlot: true);

        await OpenDrainSheetAsync(tearsDown: true);

        _dialogs.WaitForAssertion(() => Assert.Contains(
            "Cancel that drain first, then tear the slot down.", _dialogs.Find(".mud-dialog-content").TextContent));
        Assert.IsTrue(Button("Tear down").HasAttribute("disabled"));
    }

    // ── What draining would take ──

    // Why: what draining would take is asked before deciding to drain, so it is answered in the sheet where that is
    // decided: what stands here, what each needs to leave, and whether the drain would wait on an owner.
    [TestMethod]
    public async Task TheDrainSheet_ShowsWhatWouldHaveToLeave_AndWhetherItWouldWait()
    {
        var standing = Guid.CreateVersion7();
        Answers[typeof(IGetSlotDrainPlanResult)] = Stub.Of<IGetSlotDrainPlanResult>(new
        {
            SlotDrainPlan = Stub.Of<IGetSlotDrainPlan_SlotDrainPlan>(new
            {
                SlotName = "eu-west",
                SlotStatus = (SlotStatus?)SlotStatus.Schedulable,
                IsBlocked = true,
                Occupants = Stub.ListFor<IGetSlotDrainPlan_SlotDrainPlan>(
                    nameof(IGetSlotDrainPlan_SlotDrainPlan.Occupants), new { WorkloadInstanceId = standing })
            })
        });
        Answers[typeof(IGetDrainOccupantsResult)] = Stub.Of<IGetDrainOccupantsResult>(new
        {
            SlotDrainPlan = Stub.Of<IGetDrainOccupants_SlotDrainPlan>(new
            {
                Occupants = Stub.ListFor<IGetDrainOccupants_SlotDrainPlan>(
                    nameof(IGetDrainOccupants_SlotDrainPlan.Occupants),
                    new
                    {
                        WorkloadInstanceId = standing,
                        SubjectName = "ordering/order-api",
                        SubjectType = "component",
                        Lifecycle = InstanceLifecycle.Live,
                        Action = SlotOccupantAction.NewSpecVersion,
                        Blocked = true,
                        Detail = "Version '1.1.0' of its spec names no other slot here."
                    })
            })
        });

        await OpenDrainSheetAsync();

        _dialogs.WaitForAssertion(() => Assert.Contains("ordering/order-api", _dialogs.Markup));
        Assert.Contains("Stands here", _dialogs.Markup);
        Assert.Contains("stays blocked until they act.", _dialogs.Markup);
    }
}
