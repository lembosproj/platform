using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Policies;

namespace Lembos.Portal.Components.Tests;

/// <summary>A rule in the rules sheet: a card of its type, sent as that type's own member.</summary>
[TestClass]
public class PolicyRuleDraftTests
{
    private sealed record PresenceFields(string Fact, string Operator, string? Message, bool Present)
        : IPolicyRuleFields, IPresenceRuleFields
    {
        public string Type => "Presence";
    }

    private sealed record MembershipFields(string Fact, string Operator, string? Message, IReadOnlyList<string> Values, bool Excluded)
        : IPolicyRuleFields, IMembershipRuleFields
    {
        public string Type => "Membership";
    }

    // Why: the server takes a rule as the member its type names. A type mapped to another member would be refused on
    // save, or saved as something other than what the card says.
    [TestMethod]
    [DataRow("Presence", "Exists")]
    [DataRow("Comparison", "Equals")]
    [DataRow("Membership", "In")]
    [DataRow("Pattern", "Matches")]
    public void AType_IsSentAsItsOwnMember_AndReadsAsItsOperator(string type, string op)
    {
        var draft = PolicyRuleDraft.For(type);
        draft.Fact = "environment.stage";

        var sent = draft.ToInput(withMessage: true);

        Assert.AreEqual(type, draft.Type);
        Assert.AreEqual(op, draft.Operator);
        Assert.AreEqual(1, new object?[] { sent.Presence, sent.Comparison, sent.Membership, sent.Pattern }.Count(member => member is not null));
    }

    // Why: a card offers only the types its fact supports. A boolean offered a set, or a number a pattern, would be
    // refused on save after the author had filled it in.
    [TestMethod]
    public void TheTypesAFactSupports_AreReadFromItsOperators()
    {
        Assert.AreSequenceEqual(
            ["Presence", "Comparison"], [.. PolicyRuleDraft.TypesFor(["Equals", "NotEquals", "Exists", "NotExists"])]);
        Assert.AreSequenceEqual(
            ["Presence", "Comparison", "Membership", "Pattern"],
            [.. PolicyRuleDraft.TypesFor(["Equals", "In", "NotIn", "Matches", "Exists"])]);
    }

    // Why: an author choosing a membership after typing a value would lose it, and have to type it again, if the new
    // type did not keep what the old one compared.
    [TestMethod]
    public void ChangingTheType_KeepsTheFactTheMessageAndWhatItCompared()
    {
        // Given
        var comparison = (ComparisonRuleDraft)PolicyRuleDraft.For("Comparison");
        comparison.Fact = "environment.stage";
        comparison.Value = "prod";
        comparison.Message = "Production only.";

        // When
        var membership = (MembershipRuleDraft)PolicyRuleDraft.For("Membership", comparison);
        var back = (ComparisonRuleDraft)PolicyRuleDraft.For("Comparison", membership);

        // Then
        Assert.AreSequenceEqual(["prod"], membership.Values);
        Assert.AreEqual("prod", back.Value);
        Assert.AreEqual("environment.stage", back.Fact);
        Assert.AreEqual("Production only.", back.Message);
    }

    // Why: the sheet opens on the rules as the version has them. A field lost on the way in is saved back as its
    // default by the next save of the same sheet.
    [TestMethod]
    public void ARuleAsTheVersionHasIt_IsSentBackTheSame()
    {
        // Given
        var membership = PolicyRuleDraft.From(
            new MembershipFields("environment.stage", "NotIn", "Not there.", ["prod", "staging"], Excluded: true));
        var presence = PolicyRuleDraft.From(new PresenceFields("artifact.has-sbom", "NotExists", null, Present: false));

        // When
        var sentMembership = membership.ToInput(withMessage: true).Membership!;
        var sentPresence = presence.ToInput(withMessage: true);

        // Then
        Assert.AreEqual("environment.stage", sentMembership.Fact);
        Assert.AreSequenceEqual(["prod", "staging"], [.. sentMembership.Values]);
        Assert.IsTrue(sentMembership.Excluded);
        Assert.AreEqual("Not there.", sentMembership.Message);
        Assert.IsFalse(sentPresence.Presence!.Present);
        Assert.IsNull(sentPresence.Comparison);
        Assert.IsNull(sentPresence.Membership);
        Assert.IsNull(sentPresence.Pattern);
    }

    // Why: a condition refuses nobody, so a message the sheet still holds from when the row was a rule must not be sent
    // as one.
    [TestMethod]
    public void ACondition_IsSentWithoutAMessage()
    {
        var draft = PolicyRuleDraft.For("Pattern");
        draft.Fact = "artifact.source-repository";
        draft.Message = "Left over.";

        Assert.IsNull(draft.ToInput(withMessage: false).Pattern!.Message);
    }
}
