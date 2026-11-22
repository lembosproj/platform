using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// CatalogDependency replaced four collections that were typed as the other
/// aggregate roots themselves. The invariant it adds, which those collections got
/// for free from their element type, is that the dependency type and the target
/// type have to agree — the C# type system enforced that before, and something
/// has to now.
/// </summary>
[TestClass]
public class CatalogDependencyTests
{
    // Why: only an Api can be provided or consumed. Without this check,
    // "provides a database" would be a storable statement, and any consumer
    // resolving provided contracts would find a resource where a spec should be.
    [TestMethod]
    [DataRow(CatalogDependencyType.Provides, "component")]
    [DataRow(CatalogDependencyType.Provides, "resource")]
    [DataRow(CatalogDependencyType.Consumes, "component")]
    [DataRow(CatalogDependencyType.Consumes, "resource")]
    public void Constructor_WithNonApiTargetForProvidesOrConsumes_Throws(
        CatalogDependencyType type, string targetType)
    {
        // Given / When
        var construct = () => new CatalogDependency(
            type, EntityRef.To(targetType, Guid.CreateVersion7()));

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: an Api is a contract, not a running thing — nothing can depend on one in
    // the runtime sense. Consuming it is the correct relationship, and DependsOn
    // would blur the two.
    [TestMethod]
    public void Constructor_WithApiTargetForDependsOn_Throws()
    {
        // Given / When
        var construct = () => new CatalogDependency(
            CatalogDependencyType.DependsOn, EntityRef.To("api", Guid.CreateVersion7()));

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithValidTypeAndTargetPairs_IsAccepted()
    {
        // Given
        var id = Guid.CreateVersion7();

        // When / Then — the four factory methods are the only legal combinations
        Assert.AreEqual("api", CatalogDependency.Provides(id).Target.Type);
        Assert.AreEqual("api", CatalogDependency.Consumes(id).Target.Type);
        Assert.AreEqual("component", CatalogDependency.OnComponent(id).Target.Type);
        Assert.AreEqual("resource", CatalogDependency.OnResource(id).Target.Type);
    }

    [TestMethod]
    public void Constructor_WithUndefinedType_Throws()
    {
        // Given / When
        var construct = () => new CatalogDependency(
            (CatalogDependencyType)99, EntityRef.To("api", Guid.CreateVersion7()));

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithNullTarget_Throws()
    {
        // Given / When
        var construct = () => new CatalogDependency(CatalogDependencyType.Provides, null!);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: structural equality is what lets Component collapse duplicate edges and
    // diff old against new when raising the dependencies-changed event. Reference
    // equality would make both of those silently wrong.
    [TestMethod]
    public void Equals_WithSameTypeAndTarget_ReturnsTrue()
    {
        // Given
        var apiId = Guid.CreateVersion7();

        // When
        var left = CatalogDependency.Consumes(apiId);
        var right = CatalogDependency.Consumes(apiId);

        // Then
        Assert.AreEqual(left, right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
    }

    // Why: providing an Api and consuming the same Api are opposite statements. If
    // Type were left out of the equality components, one would silently replace the
    // other during deduplication.
    [TestMethod]
    public void Equals_WithSameTargetButDifferentType_ReturnsFalse()
    {
        // Given
        var apiId = Guid.CreateVersion7();

        // When
        var provides = CatalogDependency.Provides(apiId);
        var consumes = CatalogDependency.Consumes(apiId);

        // Then
        Assert.AreNotEqual(provides, consumes);
    }

    // Why: ToString is what the dependencies-changed domain event carries, keeping the
    // payload flat. It has to name both sides of the edge or the audit entry would not
    // say what changed.
    [TestMethod]
    public void ToString_NamesBothTypeAndTarget()
    {
        // Given
        var apiId = Guid.CreateVersion7();

        // When
        var rendered = CatalogDependency.Consumes(apiId).ToString();

        // Then
        Assert.Contains("Consumes", rendered);
        Assert.Contains("api", rendered);
        Assert.Contains(apiId.ToString(), rendered);
    }
}
