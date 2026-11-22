using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class QualifiedNameTests
{
    // Why: the collision QualifiedName exists to fix. Two teams naming a
    // component "api-gateway" must produce two distinct identities — under the
    // previous bare-name model they produced one.
    [TestMethod]
    public void Equals_WithSameNameInDifferentNamespaces_ReturnsFalse()
    {
        // Given
        var payments = QualifiedName.In("payments", "api-gateway");
        var checkout = QualifiedName.In("checkout", "api-gateway");

        // Then
        Assert.AreNotEqual(payments, checkout);
    }

    [TestMethod]
    public void Equals_WithSameNamespaceAndName_ReturnsTrue()
    {
        // Given
        var left = QualifiedName.In("payments", "api-gateway");
        var right = QualifiedName.In("payments", "api-gateway");

        // Then
        Assert.AreEqual(left, right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
    }

    // Why: these names become Kubernetes object names, DNS labels, and URL
    // segments. Validating here means an unusable name cannot reach the store
    // and fail much later, during provisioning.
    [TestMethod]
    [DataRow("Payments", "api-gateway")]
    [DataRow("payments", "API-Gateway")]
    [DataRow("payments", "api_gateway")]
    [DataRow("payments", "api gateway")]
    [DataRow("payments", "-api")]
    [DataRow("payments", "api-")]
    [DataRow("", "api")]
    [DataRow("payments", "")]
    [DataRow("payments", "   ")]
    public void Constructor_WithInvalidSegment_Throws(string @namespace, string name)
    {
        // Given / When
        var construct = () => QualifiedName.In(@namespace, name);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: DNS labels cap at 63 characters. A name that passes validation here
    // but is truncated downstream would silently collide with its own siblings.
    [TestMethod]
    public void Constructor_WithSegmentOver63Characters_Throws()
    {
        // Given
        var tooLong = new string('a', 64);

        // When
        var construct = () => QualifiedName.In("payments", tooLong);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithSegmentAt63Characters_IsAccepted()
    {
        // Given
        var atLimit = new string('a', 63);

        // When
        var qualified = QualifiedName.In("payments", atLimit);

        // Then
        Assert.AreEqual(atLimit, qualified.Name);
    }

    // Why: a developer writing a manifest by hand should not have to state the
    // namespace for the common case, so the bare form is deliberately accepted
    // and lands in the default namespace.
    [TestMethod]
    public void Parse_WithBareName_UsesDefaultNamespace()
    {
        // Given / When
        var qualified = QualifiedName.Parse("checkout-api");

        // Then
        Assert.AreEqual(QualifiedName.DefaultNamespace, qualified.Namespace);
        Assert.AreEqual("checkout-api", qualified.Name);
    }

    [TestMethod]
    public void Parse_OfToString_RoundTrips()
    {
        // Given
        var original = QualifiedName.In("payments", "checkout-api");

        // When
        var parsed = QualifiedName.Parse(original.ToString());

        // Then
        Assert.AreEqual(original, parsed);
        Assert.AreEqual("payments/checkout-api", original.ToString());
    }

    // Why: more than one separator is ambiguous — there is no nesting in this
    // model, so "a/b/c" is a caller error rather than something to interpret.
    [TestMethod]
    [DataRow("payments/checkout/api")]
    [DataRow("payments/")]
    [DataRow("/checkout-api")]
    [DataRow("")]
    [DataRow(null)]
    public void TryParse_WithMalformedValue_ReturnsFalse(string? value)
    {
        // Given / When
        var parsed = QualifiedName.TryParse(value, out _);

        // Then
        Assert.IsFalse(parsed);
    }

    // Why: a value object is never mutated in place — renaming produces a new
    // instance that the owning aggregate swaps in. This proves the original is
    // untouched, which is what makes the old value safe to put in an event.
    [TestMethod]
    public void WithName_LeavesOriginalUnchanged()
    {
        // Given
        var original = QualifiedName.In("payments", "checkout-api");

        // When
        var renamed = original.WithName("checkout-service");

        // Then
        Assert.AreEqual("checkout-api", original.Name);
        Assert.AreEqual("checkout-service", renamed.Name);
        Assert.AreEqual("payments", renamed.Namespace);
    }

    [TestMethod]
    public void WithNamespace_KeepsNameAndLeavesOriginalUnchanged()
    {
        // Given
        var original = QualifiedName.In("payments", "checkout-api");

        // When
        var moved = original.WithNamespace("checkout");

        // Then
        Assert.AreEqual("payments", original.Namespace);
        Assert.AreEqual("checkout", moved.Namespace);
        Assert.AreEqual("checkout-api", moved.Name);
    }
}
