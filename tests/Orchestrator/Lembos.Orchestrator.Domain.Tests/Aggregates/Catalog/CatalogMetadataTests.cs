using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// CatalogMetadata exists so the two Catalog bases — CatalogEntity and
/// VersionedCatalogEntity — share one definition of the descriptive payload instead of
/// each carrying its own. Its equality semantics decide whether a metadata edit raises
/// an audit event, so they are the part worth pinning down.
/// </summary>
[TestClass]
public class CatalogMetadataTests
{
    // Why: tags are a set. The same tags in a different order describe the same entity,
    // and treating that as a change would emit an audit event every time a client
    // happened to serialize them differently.
    [TestMethod]
    public void Equals_WithSameTagsInDifferentOrder_ReturnsTrue()
    {
        // Given
        var left = new CatalogMetadata(null, ["b", "a"], null);
        var right = new CatalogMetadata(null, ["a", "b"], null);

        // Then
        Assert.AreEqual(left, right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
    }

    // Why: links are ordered — a catalog page renders them in the order given, so
    // reordering them is a real, user-visible change.
    [TestMethod]
    public void Equals_WithSameLinksInDifferentOrder_ReturnsFalse()
    {
        // Given
        var runbook = new EntityLink("https://a.example", "A", null, null);
        var dashboard = new EntityLink("https://b.example", "B", null, null);

        // When
        var left = new CatalogMetadata(null, null, [runbook, dashboard]);
        var right = new CatalogMetadata(null, null, [dashboard, runbook]);

        // Then
        Assert.AreNotEqual(left, right);
    }

    // Why: an empty or whitespace description is not a description. Normalizing it to
    // null means "cleared" and "never set" compare equal, so clearing an
    // already-empty field raises nothing.
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Constructor_NormalizesBlankDescriptionToNull(string description)
    {
        // Given / When
        var metadata = new CatalogMetadata(description, null, null);

        // Then
        Assert.IsNull(metadata.Description);
        Assert.AreEqual(CatalogMetadata.Empty, metadata);
    }

    // Why: duplicate tags carry no extra meaning and would inflate any tag-based
    // filter's counts.
    [TestMethod]
    public void Constructor_DeduplicatesTagsCaseInsensitively()
    {
        // Given / When
        var metadata = new CatalogMetadata(null, ["pci", "PCI", "tier-1"], null);

        // Then
        Assert.HasCount(2, metadata.Tags);
    }

    // Why: tags arrive from form fields and YAML, where trailing spaces are invisible.
    // Untrimmed, "pci " and "pci" would be two different tags.
    [TestMethod]
    public void Constructor_TrimsTagsAndDropsBlankOnes()
    {
        // Given / When
        var metadata = new CatalogMetadata(null, ["  pci  ", "", "   ", "tier-1"], null);

        // Then
        Assert.AreSequenceEqual(["pci", "tier-1"], [.. metadata.Tags], SequenceOrder.InAnyOrder);
    }

    // Why: a value object is never mutated in place — each With* returns a new instance
    // that the aggregate swaps in. That is what lets the metadata-changed event carry the
    // old value safely, rather than a live reference that could still change.
    [TestMethod]
    public void WithDescription_LeavesOriginalUnchanged()
    {
        // Given
        var original = new CatalogMetadata("first", ["a"], null);

        // When
        var updated = original.WithDescription("second");

        // Then
        Assert.AreEqual("first", original.Description);
        Assert.AreEqual("second", updated.Description);
        Assert.AreSequenceEqual(["a"], [.. updated.Tags]);
    }

    [TestMethod]
    public void WithTags_KeepsDescriptionAndLinks()
    {
        // Given
        var link = new EntityLink("https://a.example", "A", null, null);
        var original = new CatalogMetadata("kept", ["old"], [link]);

        // When
        var updated = original.WithTags(["new"]);

        // Then
        Assert.AreEqual("kept", updated.Description);
        Assert.AreSequenceEqual(["new"], [.. updated.Tags]);
        Assert.AreEqual(link, updated.Links.Single());
    }

    [TestMethod]
    public void WithLinks_KeepsDescriptionAndTags()
    {
        // Given
        var original = new CatalogMetadata("kept", ["tag"], null);

        // When
        var updated = original.WithLinks([new EntityLink("https://a.example", "A", null, null)]);

        // Then
        Assert.AreEqual("kept", updated.Description);
        Assert.AreSequenceEqual(["tag"], [.. updated.Tags]);
        Assert.HasCount(1, updated.Links);
    }

    [TestMethod]
    public void Empty_HasNoDescriptionTagsOrLinks()
    {
        // Given / When / Then
        Assert.IsNull(CatalogMetadata.Empty.Description);
        Assert.IsEmpty(CatalogMetadata.Empty.Tags);
        Assert.IsEmpty(CatalogMetadata.Empty.Links);
    }
}
