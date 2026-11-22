using Lembos.Orchestrator.Application.Delivery.Environments;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// The stage vocabulary on the wire (ADR005), so a reader sorts by the server's order rather than keeping a
/// ranking of stage names of its own — which is what two Portal pages did, and which broke on an alias.
/// </summary>
[TestClass]
public class EnvironmentStagesTests
{
    [TestMethod]
    public async Task TheStagesComeInPromotionOrder()
    {
        var stages = await new ListEnvironmentStagesQueryHandler()
            .Handle(new ListEnvironmentStagesQuery(), CancellationToken.None);

        Assert.AreSequenceEqual(
            ["dev", "test", "staging", "prod"], [.. stages.Select(stage => stage.Value)]);
        Assert.IsTrue(stages.Select(stage => stage.Order).SequenceEqual(stages.Select(stage => stage.Order).Order()));
    }

    // Why: an author may type `preprod` or `live`. A reader that shows the vocabulary has to be able to say
    // what those mean, and only production is production.
    [TestMethod]
    public async Task EachStageSaysItsOtherSpellings()
    {
        var stages = await new ListEnvironmentStagesQueryHandler()
            .Handle(new ListEnvironmentStagesQuery(), CancellationToken.None);

        CollectionAssert.Contains(stages.Single(stage => stage.Value == "staging").Aliases.ToArray(), "preprod");
        Assert.AreEqual("prod", stages.Single(stage => stage.IsProduction).Value);
    }
}
