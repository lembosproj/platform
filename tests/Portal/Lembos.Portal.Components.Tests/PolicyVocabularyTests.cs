using Lembos.Portal.Components.Platform.Policies;

namespace Lembos.Portal.Components.Tests;

/// <summary>How a policy rule reads, the same in the rule editor and on a version's cards.</summary>
[TestClass]
public class PolicyVocabularyTests
{
    // Why: the server holds a rule on a set fact where any of its values meets it, and a negated rule where none does.
    // Read "is", `instance.slot-dimension is country=DE` describes a slot with one dimension, and "is not" a slot
    // merely missing one.
    [TestMethod]
    [DataRow("Equals", "has")]
    [DataRow("NotEquals", "does not have")]
    [DataRow("In", "has one of")]
    [DataRow("NotIn", "has none of")]
    [DataRow("Matches", "has one matching")]
    [DataRow("Exists", "has any")]
    [DataRow("NotExists", "has none")]
    public void ASetFactsOperator_ReadsAsHas(string op, string words) =>
        Assert.AreEqual(words, PolicyVocabulary.Operator(op, isSet: true));

    [TestMethod]
    public void AScalarFactsOperator_ReadsAsIs()
    {
        Assert.AreEqual("is", PolicyVocabulary.Operator("Equals"));
        Assert.AreEqual("is none of", PolicyVocabulary.Operator("NotIn"));
    }
}
