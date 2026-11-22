using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// How one value is said, and what it reads: the grammar a spec value, an environment value and a blueprint's own answer
/// share.
/// </summary>
[TestClass]
public class ValueExpressionTests
{
    // Why: a case asks its own rules, so its refusal cannot name what the value was for. Without the holder's subject, an
    // author with ten values sees "the literal is not JSON" and no word of which one.
    [TestMethod]
    public void ARefusal_NamesWhatTheValueWasFor()
    {
        // Given / When
        var forValue = Assert.ThrowsExactly<OrchestratorDomainException>(() => InputValue.Literal("replicas", "{"));
        var forBinding = Assert.ThrowsExactly<OrchestratorDomainException>(
            () => InputBinding.FromTemplate("ingress.host", "example.com"));
        var forWhole = Assert.ThrowsExactly<OrchestratorDomainException>(
            () => InputBinding.FromDerivation(string.Empty, "nothing"));

        // Then
        Assert.StartsWith("'replicas': the literal is not JSON", forValue.Message);
        Assert.StartsWith("'ingress.host': template 'example.com' interpolates nothing", forBinding.Message);
        Assert.StartsWith("The input's value: 'nothing' is not a derivation", forWhole.Message);
    }

    // Why: the impact index and the compatibility checks are built from what a value reads. A case that read less than
    // it says would leave an entry's readers out of "who reads this", and a removed output would break them unseen.
    [TestMethod]
    public void EachCase_ReadsWhatItSays()
    {
        // Given
        var reference = new ReferenceExpression(new EnvironmentOutputReference("tier"));
        var template = new TemplateExpression("{{ component.name }}.{{ environment.outputs.domain }}");
        var secret = new SecretExpression(new SecretReference("kv/{{ environment.name }}/db", "password", null));

        // When / Then
        Assert.AreSequenceEqual([new EnvironmentOutputReference("tier")], reference.Reads);
        Assert.AreSequenceEqual(
            [new ContextReference("component.name"), new EnvironmentOutputReference("domain")], template.Reads);
        Assert.AreSequenceEqual([new ContextReference("environment.name")], secret.Reads);
        Assert.IsEmpty(new LiteralExpression("3").Reads);
        Assert.IsEmpty(new DerivationExpression("slotDimensions").Reads);
    }

    // Why: values are compared to tell a layer that repeats the one above from one that changes it. Compared by anything
    // but what they say, the same template written twice would read as a change, and a different secret as the same.
    [TestMethod]
    public void TwoExpressions_AreEqual_WhenTheySayTheSame()
    {
        // Given / When
        var template = new TemplateExpression("{{ environment.name }}.example.com");
        var secret = new SecretExpression(new SecretReference("kv/production/db", "password", null));

        // Then
        Assert.AreEqual(new TemplateExpression("{{ environment.name }}.example.com"), template);
        Assert.AreEqual(new SecretExpression(new SecretReference("kv/production/db", "password", null)), secret);
        Assert.AreNotEqual(new SecretExpression(new SecretReference("kv/staging/db", "password", null)), secret);
        Assert.AreNotEqual<ValueExpression>(new LiteralExpression("\"x.example.com\""), template);
    }
}
