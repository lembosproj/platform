using Lembos.Orchestrator.Application.Governance.Policies;

namespace Lembos.Orchestrator.Application.Tests.Governance;

/// <summary>
/// The fact vocabulary on the wire, as the policy editor reads it.
/// </summary>
[TestClass]
public class PolicyFactsTests
{
    // Why: a set fact is met by any member and a negated rule by none, so an editor that cannot tell it apart words
    // `instance.slot-dimension is country=DE` as if the slot had one dimension — and every other fact as a set.
    [TestMethod]
    public async Task OnlyTheSlotDimensionIsASet()
    {
        var facts = await new ListPolicyFactsQueryHandler()
            .Handle(new ListPolicyFactsQuery(), CancellationToken.None);

        Assert.AreSequenceEqual(["instance.slot-dimension"], [.. facts.Where(fact => fact.IsSet).Select(fact => fact.Field)]);
    }
}
