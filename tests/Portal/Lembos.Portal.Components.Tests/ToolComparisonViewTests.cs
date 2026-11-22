using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>How a level's rows stand to its tool, worded for its tables and sheets in the tool's own name.</summary>
[TestClass]
public class ToolComparisonViewTests
{
    private static ILevelToolComparisonFields Reading(bool ofSource = true) => Stub.Of<ILevelToolComparisonFields>(new
    {
        Id = Guid.CreateVersion7(),
        Comparison = Stub.For<ILevelToolComparisonFields>("Comparison", new
        {
            OfSource = ofSource,
            Inputs = Stub.ListFor<IToolComparisonFields>("Inputs",
                new { Name = "region", Comparison = "Same", Aspects = (IReadOnlyList<string>)[], Declared = (object?)null },
                new { Name = "size", Comparison = "Differs", Aspects = (IReadOnlyList<string>)["type", "default"], Declared = (object?)null },
                new { Name = "legacy", Comparison = "NotInTool", Aspects = (IReadOnlyList<string>)[], Declared = (object?)null },
                new { Name = "zone", Comparison = "NotTaken", Aspects = (IReadOnlyList<string>)[], Declared = (object?)null }),
            Outputs = Stub.ListFor<IToolComparisonFields>("Outputs")
        })
    });

    // Why: a row is the tool's to change only where the tool declares it as the version takes it — the same, or
    // differing. One the tool does not declare, or declares and the version does not take, is the version's whole.
    [TestMethod]
    public void ARowIsTheTools_WhereItDeclaresIt_AndEachOtherIsSaidOnItsRow()
    {
        // When
        var view = ToolComparisonView.Of(Tools.Terraform, Reading());

        // Then
        Assert.IsNotNull(view.DeclaredInput("region"));
        Assert.IsNotNull(view.DeclaredInput("size"));
        Assert.IsNull(view.DeclaredInput("legacy"));
        Assert.IsNull(view.DeclaredInput("zone"));
        Assert.AreEqual("differs from the module: type, default", view.InputRemarks["size"]);
        Assert.AreEqual("not in the module", view.InputRemarks["legacy"]);
        Assert.IsFalse(view.InputRemarks.ContainsKey("region"));
        Assert.Contains("The module also declares zone, which this version does not take.", view.InputsNotTaken ?? string.Empty);
        Assert.IsNull(view.OutputsNotTaken);
    }

    // Why: what was read of a source the level no longer names says nothing of it; a sheet leaving fields to that tool
    // would lock what the author is free to change.
    [TestMethod]
    public void AReadingOfAnotherSource_LeavesEveryRowTheVersions()
    {
        var view = ToolComparisonView.Of(Tools.Helm, Reading(ofSource: false));

        Assert.IsNull(view.DeclaredInput("region"));
        Assert.IsEmpty(view.InputRemarks);
        Assert.AreEqual("chart", view.Tool);
    }
}
