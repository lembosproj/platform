using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// PolicyRule carries the invariant that keeps the three authorization layers from
/// collapsing into each other: <b>a rule states a condition on facts, never an identity.</b>
/// Without it, "only these five users may deploy to prod" would be storable as a policy —
/// an access-control list in the governance aggregate, after which "what may Alice touch?"
/// could only be answered by evaluating every policy in existence.
/// </summary>
[TestClass]
public class PolicyRuleTests
{
    // ── The no-identities invariant ──

    // Why: a bare Guid is what someone pastes from a UI when they mean "this user". It is
    // the most likely way an ACL would get into a policy, so it is rejected outright.
    [TestMethod]
    public void Constructor_WithBareGuidValue_Throws()
    {
        // Given / When
        var construct = () => PolicyRule.Equals(
            PolicyFact.ArtifactSourceRepository, Guid.CreateVersion7().ToString());

        // Then
        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(construct);
        Assert.Contains("entity id", exception.Message);
    }

    // Why: the rendered reference form is the other way an identity would arrive. The
    // message distinguishes principals from other entities because the fix differs — a
    // principal means "express it as a permission", anything else means "use PolicyScope".
    [TestMethod]
    [DataRow("user")]
    [DataRow("group")]
    [DataRow("role")]
    [DataRow("service-account")]
    public void Constructor_WithPrincipalReferenceValue_ThrowsExplainingTheAlternative(string principalType)
    {
        // Given
        var value = $"{principalType}:{Guid.CreateVersion7()}";

        // When
        var construct = () => PolicyRule.Equals(PolicyFact.ArtifactSourceRepository, value);

        // Then
        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(construct);
        Assert.Contains("permission", exception.Message);
    }

    // Why: naming a non-principal entity is also wrong, but for a different reason —
    // selecting *what* a policy governs is PolicyScope's job. Allowing it in a rule would
    // give scoping two mechanisms that could disagree.
    [TestMethod]
    public void Constructor_WithNonPrincipalEntityReferenceValue_ThrowsPointingAtPolicyScope()
    {
        // Given
        var value = $"component:{Guid.CreateVersion7()}";

        // When
        var construct = () => PolicyRule.Equals(PolicyFact.ArtifactSourceRepository, value);

        // Then
        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(construct);
        Assert.Contains("PolicyScope", exception.Message);
    }

    // Why: an identity hidden inside a set would slip past a check that only looked at the first value. Each member
    // is checked separately.
    [TestMethod]
    public void Constructor_WithIdentityHiddenInASet_Throws()
    {
        // Given
        string[] values = ["prod", Guid.CreateVersion7().ToString()];

        // When
        var construct = () => new MembershipRule(PolicyFact.EnvironmentStage, values, excluded: false);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: the supported way to express "only authorized people may approve" — a condition
    // naming a permission, which RBAC and ownership then answer. This must be accepted, or
    // the invariant above would have blocked the legitimate case too.
    [TestMethod]
    public void Constructor_WithRequiredPermissionValue_IsAccepted()
    {
        // Given / When
        var rule = PolicyRule.Equals(
            PolicyFact.ArtifactSourceRepository, "automation:workflows:write");

        // Then
        Assert.AreEqual("automation:workflows:write", rule.Value);
    }

    // ── Fact and operator agreement ──

    // Why: comparing text with GreaterThan is not a subtle bug to discover at evaluation
    // time — it is a rule that cannot mean anything, so it should not be storable.
    [TestMethod]
    public void Constructor_WithNumericOperatorOnTextFact_Throws()
    {
        // Given / When
        var construct = () => new ComparisonRule(PolicyFact.EnvironmentStage, PolicyComparison.GreaterThan, "prod");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithInOnBooleanFact_Throws()
    {
        // Given / When
        var construct = () => new MembershipRule(PolicyFact.ArtifactIsSigned, ["true", "false"], excluded: false);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithUndefinedComparison_Throws()
    {
        // Given / When
        var construct = () => new ComparisonRule(PolicyFact.EnvironmentStage, (PolicyComparison)99, "prod");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Value requirements ──

    // Why: most operators are meaningless without something to compare against, and a rule
    // with an empty expected value would compare against the empty string — passing or
    // failing for reasons its author never intended.
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Constructor_WithBlankValueForComparingOperator_Throws(string value)
    {
        // Given / When
        var construct = () => PolicyRule.Equals(PolicyFact.EnvironmentStage, value);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: a presence rule asks only whether a fact is given, so it has no value to be given — a caller is never made
    // to supply a meaningless one, and it reads as the operator it is.
    [TestMethod]
    [DataRow(true, PolicyRuleOperator.Exists)]
    [DataRow(false, PolicyRuleOperator.NotExists)]
    public void APresenceRule_TakesNoValue_AndReadsAsItsOperator(bool present, PolicyRuleOperator ruleOperator)
    {
        // Given / When
        var rule = new PresenceRule(PolicyFact.ArtifactSourceRepository, present);

        // Then
        Assert.AreEqual(ruleOperator, rule.Operator);
        Assert.Contains(ruleOperator.ToString(), rule.ToString());
    }

    [TestMethod]
    public void Constructor_WithNullFact_Throws()
    {
        // Given / When
        var construct = () => new ComparisonRule(null!, PolicyComparison.Equals, "x");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Rendering and equality ──

    // Why: ToString is what a PolicyVersion's rule summary and the published domain event
    // carry, so it has to name the fact, the operator, and the value — a summary missing any
    // of the three cannot be read back as the condition it describes.
    [TestMethod]
    public void ToString_NamesFactOperatorAndValue()
    {
        // Given
        var rule = PolicyRule.Equals(PolicyFact.EnvironmentStage, "prod");

        // When
        var rendered = rule.ToString();

        // Then
        Assert.Contains("environment.stage", rendered);
        Assert.Contains("Equals", rendered);
        Assert.Contains("prod", rendered);
    }

    // Why: equality is what tells the database a version's rules changed. With the message left out, a draft whose
    // only change was a reworded refusal saved nothing, and the old wording stayed. What the rule enforces, and so the
    // version's content hash, is its one line, which leaves the message out.
    [TestMethod]
    public void Equals_IncludesTheMessage_AndTheOneLineLeavesItOut()
    {
        // Given
        var withMessage = PolicyRule.Equals(PolicyFact.EnvironmentStage, "prod", "one wording");
        var withAnother = PolicyRule.Equals(PolicyFact.EnvironmentStage, "prod", "another wording");

        // Then
        Assert.AreNotEqual<PolicyRule>(withMessage, withAnother);
        Assert.AreEqual(withMessage.ToString(), withAnother.ToString());
    }

    // Why: a set is a list, which a record compares by reference; two rules naming the same set are the same rule.
    [TestMethod]
    public void Equals_ComparesASetByItsMembers()
    {
        // Given
        var one = PolicyRule.OneOf(PolicyFact.EnvironmentStage, ["prod", "staging"]);
        var other = PolicyRule.OneOf(PolicyFact.EnvironmentStage, ["prod", "staging"]);

        // Then
        Assert.AreEqual(one, other);
        Assert.AreEqual(one.GetHashCode(), other.GetHashCode());
    }

    [TestMethod]
    public void Equals_DistinguishesOperator()
    {
        // Given
        var equals = new ComparisonRule(PolicyFact.EnvironmentStage, PolicyComparison.Equals, "prod");
        var notEquals = new ComparisonRule(PolicyFact.EnvironmentStage, PolicyComparison.NotEquals, "prod");

        // Then
        Assert.AreNotEqual(equals, notEquals);
    }

    // Why: values arrive from YAML and form fields where trailing spaces are invisible.
    // Untrimmed, "prod " would never match the stage "prod".
    [TestMethod]
    public void Constructor_TrimsValue()
    {
        // Given / When
        var rule = PolicyRule.Equals(PolicyFact.EnvironmentStage, "  prod  ");

        // Then
        Assert.AreEqual("prod", rule.Value);
    }

    // ── Set facts ──

    private static PolicyFacts InSlot(params string[] dimensions) =>
        PolicyFacts.Create().AddEach(PolicyFact.SlotDimension, dimensions).Build();

    // Why: a slot is distinguished along several dimensions at once. A rule naming one of them has to hold for a slot
    // declaring it among others, or a residency guardrail would match only slots with a single dimension.
    [TestMethod]
    public void Evaluate_ASetFact_MeetsARuleWhereAnyMemberDoes()
    {
        // Given
        var rule = PolicyRule.Equals(PolicyFact.SlotDimension, "country=DE");

        // When
        var outcome = rule.Evaluate(InSlot("region=eu-west-1", "country=DE"));

        // Then
        Assert.AreEqual(PolicyRuleOutcome.Satisfied, outcome);
    }

    // Why: a negated rule is about the whole slot. Read per member, "not in Germany" would pass a German slot because
    // its region dimension is not country=DE.
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Evaluate_ASetFact_MeetsANegatedRuleOnlyWhereNoMemberMeetsWhatItNegates(bool membership)
    {
        // Given
        PolicyRule rule = membership
            ? new MembershipRule(PolicyFact.SlotDimension, ["country=DE", "country=AT"], excluded: true)
            : new ComparisonRule(PolicyFact.SlotDimension, PolicyComparison.NotEquals, "country=DE");

        // When
        var german = rule.Evaluate(InSlot("region=eu-west-1", "country=DE"));
        var swedish = rule.Evaluate(InSlot("region=eu-north-1", "country=SE"));

        // Then
        Assert.AreEqual(PolicyRuleOutcome.Violated, german);
        Assert.AreEqual(PolicyRuleOutcome.Satisfied, swedish);
    }

    // Why: a slot declaring no dimensions is a known answer. Left undecided it would block every run into an
    // undivided environment under a guardrail that is only about divided ones.
    [TestMethod]
    public void Evaluate_AnEmptySet_DecidesTheRule()
    {
        // Given
        var rule = PolicyRule.Equals(PolicyFact.SlotDimension, "country=DE");
        var exists = new PresenceRule(PolicyFact.SlotDimension, true);

        // When / Then
        Assert.AreEqual(PolicyRuleOutcome.Violated, rule.Evaluate(InSlot()));
        Assert.AreEqual(PolicyRuleOutcome.Violated, exists.Evaluate(InSlot()));
        Assert.AreEqual(PolicyRuleOutcome.Indeterminate, rule.Evaluate(PolicyFacts.None));
    }

    // Why: the fact is supplied as key=value. A bare slot name or value would be stored, never match anything, and
    // look like a working residency guardrail.
    [TestMethod]
    [DataRow("eu-west", null)]
    [DataRow("country=DE", "DE")]
    public void Constructor_WithASlotDimensionThatIsNotKeyEqualsValue_Throws(string first, string? second)
    {
        // Given
        string[] values = second is null ? [first] : [first, second];

        // When
        var construct = () => PolicyRule.OneOf(PolicyFact.SlotDimension, values);

        // Then
        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(construct);
        Assert.Contains("key=value", exception.Message);
    }

    [TestMethod]
    public void Constructor_WithASlotDimension_TrimsEachSide()
    {
        // Given / When
        var rule = PolicyRule.Equals(PolicyFact.SlotDimension, "country = DE");

        // Then
        Assert.AreEqual("country=DE", rule.Value);
    }

    // Why: a set supplied one member at a time would be refused as a duplicate on its second member, or — were that
    // allowed — decided by whichever contributor wrote last.
    [TestMethod]
    public void Builder_RefusesASetFactSuppliedAsOneValue()
    {
        // Given / When
        var add = () => PolicyFacts.Create().Add(PolicyFact.SlotDimension, "country=DE");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(add);
    }
}
