using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// LifecycleStage is closed rather than free-form because governance policies match on it.
/// A guardrail scoped to "production" has to match every component that is in production; a
/// free-form field would let one be tagged "Production" or "prod" instead, leaving the
/// guardrail looking configured while enforcing nothing.
/// </summary>
[TestClass]
public class LifecycleStageTests
{
    // Why: the closed-set contract. A plausible-looking value that is not a declared
    // stage must fail loudly at the edge rather than reach a policy that will never
    // match it.
    [TestMethod]
    [DataRow("prod")]
    [DataRow("live")]
    [DataRow("PRODUCTION-ish")]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow(null)]
    public void TryParse_WithUnknownValue_ReturnsFalse(string? value)
    {
        // Given / When
        var parsed = LifecycleStage.TryParse(value, out _);

        // Then
        Assert.IsFalse(parsed);
    }

    // Why: casing and stray whitespace are what a hand-written manifest or a form field
    // actually contains. Normalizing them here is the difference between a policy that
    // matches and one that quietly does not.
    [TestMethod]
    [DataRow("production")]
    [DataRow("Production")]
    [DataRow("PRODUCTION")]
    [DataRow("  production  ")]
    public void TryParse_IsCaseAndWhitespaceInsensitive(string value)
    {
        // Given / When
        var parsed = LifecycleStage.TryParse(value, out var stage);

        // Then
        Assert.IsTrue(parsed);
        Assert.AreEqual(LifecycleStage.Production, stage);
    }

    // Why: parsing must return the declared instance, not a new equal one, so the
    // closed set really is closed and reference-based shortcuts stay safe.
    [TestMethod]
    public void Parse_ReturnsTheDeclaredInstance()
    {
        // Given / When
        var parsed = LifecycleStage.Parse("experimental");

        // Then
        Assert.AreSame(LifecycleStage.Experimental, parsed);
    }

    // Why: the error message has to list the valid stages, because the caller supplying
    // a bad one usually does not know what the closed set contains.
    [TestMethod]
    public void Parse_WithUnknownValue_ThrowsListingKnownStages()
    {
        // Given / When
        var parse = () => LifecycleStage.Parse("prod");

        // Then
        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(parse);
        Assert.Contains("production", exception.Message);
        Assert.Contains("experimental", exception.Message);
    }

    [TestMethod]
    public void GetAll_ReturnsEveryDeclaredStage()
    {
        // Given / When
        var all = LifecycleStage.GetAll();

        // Then
        Assert.HasCount(5, all);
        Assert.AreSequenceEqual(
            ["experimental", "beta", "production", "deprecated", "retired"], [.. all.Select(stage => stage.Value)], SequenceOrder.InAnyOrder);
    }

    // Why: every declared stage has to round-trip through its own string form, or the
    // value stored in a domain event payload could not be read back.
    [TestMethod]
    public void EveryDeclaredStage_RoundTripsThroughItsStringForm()
    {
        foreach (var stage in LifecycleStage.GetAll())
        {
            // Given / When
            var parsed = LifecycleStage.Parse(stage.ToString());

            // Then
            Assert.AreSame(stage, parsed);
        }
    }

    [TestMethod]
    public void Equals_ComparesByValue()
    {
        // Given / When / Then
        Assert.AreEqual(LifecycleStage.Production, LifecycleStage.Parse("production"));
        Assert.AreNotEqual(LifecycleStage.Production, LifecycleStage.Beta);
    }
}
