using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Lembos.Portal.Components.Shared.Contract;

namespace Lembos.Portal.Components.Tests;

/// <summary>Who answers an input the author adds in the sheet, before the author chooses (ADR014).</summary>
[TestClass]
public class InputDraftTests
{
    // Why: an environment blueprint's inputs are its environment's. Started as the spec's, every input added there had to
    // be moved by hand, and the server's import already starts them as the environment's.
    [TestMethod]
    public void AnInputAddedToAnEnvironmentBlueprint_IsTheEnvironments()
    {
        var draft = InputDraft.New(ContractPresentation.Environment);

        Assert.AreEqual(ContractPresentation.Environment, draft.Whole.Provider);
        Assert.AreEqual(ContractPresentation.Environment, draft.Newcomer);
    }

    [TestMethod]
    [DataRow("Component")]
    [DataRow("Resource")]
    public void AnInputAddedToAnyOtherBlueprint_IsTheSpecs(string blueprintType) =>
        Assert.AreEqual(ContractPresentation.Spec, InputDraft.New(blueprintType).Whole.Provider);
}
