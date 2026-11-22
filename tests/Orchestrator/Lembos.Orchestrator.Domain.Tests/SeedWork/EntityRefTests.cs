using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class EntityRefTests
{
    // Why: EntityRef replaced three untyped pointers that could not be compared
    // with each other. Structural equality is the whole reason it exists — if
    // two references to the same entity were not equal, nothing downstream
    // (dedup, drift comparison, policy matching) would work.
    [TestMethod]
    public void Equals_WithSameTypeAndId_ReturnsTrue()
    {
        // Given
        var id = Guid.CreateVersion7();

        // When
        var left = EntityRef.To("component", id);
        var right = EntityRef.To("component", id);

        // Then
        Assert.AreEqual(left, right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
    }

    // Why: the same id under a different type is a different entity. Without
    // Type in the equality components, a component and an environment that
    // happened to share an id would compare equal.
    [TestMethod]
    public void Equals_WithSameIdButDifferentType_ReturnsFalse()
    {
        // Given
        var id = Guid.CreateVersion7();

        // When
        var component = EntityRef.To("component", id);
        var environment = EntityRef.To(DeliveryEntityTypes.Environment, id);

        // Then
        Assert.AreNotEqual(component, environment);
    }

    // Why: an empty id is the default value of Guid, so it is what a forgotten
    // assignment produces. Rejecting it at construction stops a reference that
    // points at nothing from reaching the store.
    [TestMethod]
    public void Constructor_WithEmptyId_Throws()
    {
        // Given / When
        var construct = () => EntityRef.To("component", Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Type shares its vocabulary with IDomainEvent.EntityType, which is
    // kebab-case. Accepting "Component" or "execution_target" would give the
    // same entity two spellings and silently break equality.
    [TestMethod]
    [DataRow("Component")]
    [DataRow("execution_target")]
    [DataRow("execution target")]
    [DataRow("-component")]
    [DataRow("component-")]
    [DataRow("")]
    [DataRow("   ")]
    public void Constructor_WithNonKebabCaseType_Throws(string type)
    {
        // Given / When
        var construct = () => EntityRef.To(type, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: multi-word kebab-case types already exist in the permission set
    // ("execution-targets"), so hyphens must be accepted inside the string even
    // though they are rejected at either end.
    [TestMethod]
    public void Constructor_WithHyphenatedType_IsAccepted()
    {
        // Given / When
        var reference = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

        // Then
        Assert.AreEqual("execution-target", reference.Type);
    }

    // Why: ToString/Parse is the wire form used by policy rule values, claims,
    // and request bodies. It has to round-trip exactly, or a reference read back
    // from storage would not equal the one written.
    [TestMethod]
    public void Parse_OfToString_RoundTrips()
    {
        // Given
        var original = EntityRef.To("resource", Guid.CreateVersion7());

        // When
        var parsed = EntityRef.Parse(original.ToString());

        // Then
        Assert.AreEqual(original, parsed);
    }

    // Why: TryParse is the guard for untrusted input. A well-formed-looking
    // string can still be invalid, and every one of these shapes is something a
    // caller could plausibly send.
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("component")]
    [DataRow("component:")]
    [DataRow(":0198c0de-0000-7000-8000-000000000000")]
    [DataRow("component:not-a-guid")]
    [DataRow("Component:0198c0de-0000-7000-8000-000000000000")]
    [DataRow("component:00000000-0000-0000-0000-000000000000")]
    public void TryParse_WithMalformedValue_ReturnsFalse(string? value)
    {
        // Given / When
        var parsed = EntityRef.TryParse(value, out _);

        // Then
        Assert.IsFalse(parsed);
    }

    // Why: Parse must fail loudly rather than return a null reference that only
    // blows up later, further from the bad input.
    [TestMethod]
    public void Parse_WithMalformedValue_Throws()
    {
        // Given / When
        var parse = () => EntityRef.Parse("component:not-a-guid");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(parse);
    }
}
