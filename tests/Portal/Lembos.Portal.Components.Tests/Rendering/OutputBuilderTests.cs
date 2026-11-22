using Bunit;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

[TestClass]
public class OutputBuilderTests : PortalTestContext
{
    // Why: the sheet's Add button is enabled by the draft's Problem(), which the sheet computes, not the builder. The
    // builder told it nothing, so Add kept the state it had for an empty draft — disabled — however the output was
    // filled in, and no output could be added to a blueprint from the Portal.
    [TestMethod]
    public void EditingTheOutput_TellsTheSheet_SoItsAddButtonFollowsTheDraft()
    {
        var draft = new OutputDraft { Source = OutputDraft.Template };
        var changes = 0;

        var cut = Render<OutputBuilder>(parameters => parameters
            .Add(builder => builder.Draft, draft)
            .Add(builder => builder.Tool, Tools.Helm)
            .Add(builder => builder.Changed, () => changes++));

        cut.Find("input[aria-label='Name']").Input("endpoint");
        var afterName = changes;
        cut.Find("[aria-label='Template']").Input("{{ release.name }}.{{ release.namespace }}.svc:6379");

        Assert.IsGreaterThan(0, afterName);
        Assert.IsGreaterThan(afterName, changes);
        Assert.IsNull(draft.Problem());
    }
}
