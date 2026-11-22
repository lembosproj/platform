using Bunit;
using Lembos.Core.Delivery;
using Lembos.Portal.Components.Shared.Delivery;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>Which slots of an environment a stage runs in, and the order a release deploys to them (ADR015).</summary>
[TestClass]
public class StageSlotsEditorTests : PortalTestContext
{
    private static readonly DesignEnvironment Prod = new(
        Guid.CreateVersion7(), "northwind/prod", "prod", 40, true,
        [new DesignSlot("eu-west", []), new DesignSlot("eu-north", ["eu-west"]), new DesignSlot("us-east", ["eu-west"])]);

    private static readonly string[] Chosen = ["eu-west", "eu-north", "us-east"];

    // Why: setting an order of its own must change nothing until a slot is moved — it starts as the rounds the
    // environment's order makes — or an author who only looked would save a different release.
    [TestMethod]
    public void SettingItsOwnOrder_StartsFromTheEnvironments()
    {
        // Given
        IReadOnlyList<IReadOnlyList<string>>? sent = null;
        var cut = Render<StageSlotsEditor>(parameters => parameters
            .Add(editor => editor.Environment, Prod)
            .Add(editor => editor.Slots, Chosen)
            .Add(editor => editor.RoundsChanged, (IReadOnlyList<IReadOnlyList<string>>? rounds) => sent = rounds));

        // When
        cut.FindAll("button").Single(button => button.TextContent.Contains("Set its own order")).Click();

        // Then
        Assert.HasCount(2, sent!);
        Assert.AreSequenceEqual(["eu-west"], [.. sent![0]]);
        Assert.AreSequenceEqual(["eu-north", "us-east"], [.. sent[1]]);
    }

    // Why: with an order of its own each slot says what it waits for in that order, and going back to the environment's
    // sends none, which is what the server reads as following the environment.
    [TestMethod]
    public void WithItsOwnOrder_EachSlotSaysWhatItWaitsFor_AndTheEnvironmentsOrderClearsIt()
    {
        // Given
        IReadOnlyList<IReadOnlyList<string>>? sent = [["unchanged"]];
        var cut = Render<StageSlotsEditor>(parameters => parameters
            .Add(editor => editor.Environment, Prod)
            .Add(editor => editor.Slots, Chosen)
            .Add(editor => editor.Rounds, [["eu-north", "us-east"], ["eu-west"]])
            .Add(editor => editor.RoundsChanged, (IReadOnlyList<IReadOnlyList<string>>? rounds) => sent = rounds));

        // Then
        var notes = cut.FindAll(".slots-editor-name").Select(row => row.TextContent).ToList();
        Assert.IsFalse(notes[1].Contains("after", StringComparison.Ordinal), "eu-north goes first.");
        Assert.Contains("after eu-north, us-east", notes[0]);
        Assert.HasCount(3, cut.FindAll(".slots-editor-round"));

        // When
        cut.FindAll("button").Single(button => button.TextContent.Contains("Use northwind/prod's order")).Click();

        // Then
        Assert.IsNull(sent);
    }
}
