using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// The persisted half of the value grammar: what an author writes, as opposed to what a blueprint
/// declares for them.
/// </summary>
/// <remarks>
/// Everything a value can be checked against on its own is checked here, at construction, so that a
/// value that reached storage is already coherent. What is deliberately absent is everything that
/// needs somebody else's aggregate — whether the property exists, who owns it, whether the target
/// publishes the output. Those live where the blueprint can actually be loaded.
/// </remarks>
[TestClass]
public class InputValueTests
{
    private static EntityRef Resource() => EntityRef.To("resource", Guid.CreateVersion7());

    // ── Exactly one of four ──

    [TestMethod]
    public void Literal_KeepsTheJsonItWasGiven()
    {
        // Given / When
        var value = InputValue.Literal("replicas", "3");

        // Then
        Assert.AreEqual("replicas", value.Name);
        Assert.AreEqual(new LiteralExpression("3"), value.Expression);
        Assert.IsNull(value.DependencyTarget);
    }

    // Why: a literal is the one shape whose content the platform passes through untouched, so the
    // last point at which "is this even JSON" can be asked cheaply is here.
    [TestMethod]
    public void Literal_ThatIsNotJson_IsRefused()
    {
        // Given / When
        var write = () => InputValue.Literal("replicas", "three");

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(write);
        Assert.Contains("not JSON", error.Message);
    }

    [TestMethod]
    public void From_CarriesTheReference()
    {
        // Given
        var target = Resource();

        // When
        var value = InputValue.From(
            "database.url", ValueReference.ToDependency(target, "connection_string"));

        // Then
        var read = Assert.IsInstanceOfType<ReferenceExpression>(value.Expression).Reference;
        Assert.AreEqual(ValueReferenceScope.Dependency, read.Type);
        Assert.AreEqual(target, value.DependencyTarget);
        Assert.AreEqual("connection_string", Assert.IsInstanceOfType<DependencyReference>(read).Output);
    }

    // Why: the entry is what separates a dependency from every other scope. A stored dependency with nothing to read
    // from is a pointer that looks structured and points nowhere.
    [TestMethod]
    public void Reference_DependencyWithNoTarget_IsRefused()
    {
        // Given / When
        var write = () => ValueReference.FromColumns(ValueReferenceScope.Dependency, "connection_string", null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(write);
    }

    // Why: the other direction. A stored context read carrying an entry would be an entry nothing ever consults, which
    // is a lie the storage would keep repeating.
    [TestMethod]
    public void Reference_ContextWithATarget_IsRefused()
    {
        // Given / When
        var write = () => ValueReference.FromColumns(ValueReferenceScope.Context, "environment.stage", Resource());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(write);
    }

    [TestMethod]
    public void FromTemplate_ResolvesEveryHole()
    {
        // Given / When
        var value = InputValue.FromTemplate(
            "ingress.host", "{{ component.name }}.{{ environment.outputs.baseDomain }}");

        // Then
        Assert.HasCount(2, value.Expression.Reads);
        Assert.AreEqual(ValueReferenceScope.EnvironmentOutputs, value.Expression.Reads[1].Type);
    }

    [TestMethod]
    public void FromTemplate_WithAnUnknownHole_IsRefused()
    {
        // Given / When
        var write = () => InputValue.FromTemplate("ingress.host", "{{ env.name }}.example");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(write);
    }

    [TestMethod]
    public void FromDerivation_OutsideTheVocabulary_IsRefused()
    {
        // Given / When
        var write = () => InputValue.FromDerivation("secrets", "secrets");

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(write);
        Assert.Contains("not a derivation", error.Message);
    }

    // ── What the impact index is built from ──

    // Why: the reason a reference is stored decomposed rather than as the string it was written
    // as. Everything downstream — the archive refusal, the impact query — reads this.
    [TestMethod]
    public void References_CollectsHolesAndDirectReadsAlike()
    {
        // Given
        var target = Resource();

        // When
        var direct = InputValue.From("url", ValueReference.ToDependency(target, "endpoint"));
        var interpolated = InputValue.FromTemplate("host", "{{ environment.name }}.example");
        var literal = InputValue.Literal("replicas", "2");

        // Then
        Assert.AreEqual(target, Assert.IsInstanceOfType<DependencyReference>(direct.Expression.Reads.Single()).Entry);
        Assert.ContainsSingle(interpolated.Expression.Reads);
        Assert.IsEmpty(literal.Expression.Reads);
    }

    // Why: presentation, not storage — but the rendering is what an author reads back, so it has
    // to say the same thing they wrote.
    [TestMethod]
    public void Reference_RendersInTheFormAnAuthorWrites()
    {
        // Given
        var target = Resource();

        // When / Then
        Assert.AreEqual(
            $"from:{target}:connection_string",
            ValueReference.ToDependency(target, "connection_string").ToString());
        Assert.AreEqual(
            "environment.outputs.tier",
            new EnvironmentOutputReference("tier").ToString());
    }

    // Why: values in a JSON column are stored as written and read back through the author's vocabulary, which has no
    // word for a dependency, so every value reading one was lost on its next read — an environment's threw, a
    // placement's override was dropped without a word.
    [TestMethod]
    public void AWrittenReference_ReadsBack_ADependencyIncluded()
    {
        // Given
        ValueReference[] written =
        [
            ValueReference.ToDependency(Resource(), "connection_string"),
            new ArtifactReference("digest"),
            new EnvironmentOutputReference("tier"),
            new ContextReference("environment.stage")
        ];

        // When
        var read = written.Select(reference => ValueReference.TryReadWritten(reference.ToString(), out var back) ? back : null);

        // Then
        Assert.AreSequenceEqual(written, [.. read]);
        Assert.IsFalse(ValueReference.TryReadWritten("from:resource:connection_string", out _));
        Assert.IsFalse(ValueVocabulary.TryResolveReference(written[0].ToString(), out _, out _));
    }
}
