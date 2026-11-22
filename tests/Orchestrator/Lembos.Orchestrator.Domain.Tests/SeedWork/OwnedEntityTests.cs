using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class OwnedEntityTests
{
    private sealed class TestCreator : Entity
    {
        public TestCreator(Guid id) => Id = id;
    }

    private sealed class TestOwner : Entity
    {
        public TestOwner(Guid id) => Id = id;
    }

    private sealed class TestOwnedEntity(Guid ownerId, Guid? createdById = null)
        : OwnedEntity<TestCreator, TestOwner>(ownerId, createdById)
    {
        public (Guid OldOwnerId, Guid NewOwnerId)? LastOwnerChange { get; private set; }

        protected override void OnOwnerChanged(Guid oldOwnerId, Guid newOwnerId) =>
            LastOwnerChange = (oldOwnerId, newOwnerId);
    }

    // Why: every owned aggregate (Catalog types, Policy, ConfigSet,
    // Environment, Blueprint, ExecutionTarget) relies on this base constructor
    // to reject an unowned entity — an entity with no owner can't be governed
    // or authorized against.
    [TestMethod]
    public void Constructor_WithEmptyOwnerId_Throws()
    {
        // Given
        var emptyOwnerId = Guid.Empty;

        // When
        var construct = () => new TestOwnedEntity(emptyOwnerId);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: this constructor replaced the duplicated Id/OwnerId/CreatedAt/
    // CreatedById/Version boilerplate previously hand-copied into 6 aggregates
    // (CatalogEntity, Policy, ConfigSet, Environment, Blueprint,
    // ExecutionTarget). If it regresses, every one of them loses its audit
    // and ownership baseline at once.
    [TestMethod]
    public void Constructor_SetsOwnerIdCreatedAtAndVersion()
    {
        // Given
        var ownerId = Guid.NewGuid();
        var createdById = Guid.NewGuid();

        // When
        var entity = new TestOwnedEntity(ownerId, createdById);

        // Then
        Assert.AreNotEqual(Guid.Empty, entity.Id);
        Assert.AreEqual(ownerId, entity.OwnerId);
        Assert.AreEqual(createdById, entity.CreatedById);
        Assert.AreEqual(1, entity.ConcurrencyToken);
        Assert.IsGreaterThan(DateTimeOffset.MinValue, entity.CreatedAt);
    }

    // Why: ownership must never be transferred to "nobody" — an empty owner
    // would leave the entity ungoverned.
    [TestMethod]
    public void ChangeOwner_WithEmptyNewOwnerId_Throws()
    {
        // Given
        var entity = new TestOwnedEntity(Guid.NewGuid());

        // When
        var changeOwner = () => entity.ChangeOwner(Guid.Empty, modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeOwner);
    }

    // Why: ChangeOwner is the one shared mutation every owned aggregate gets
    // for free — it must both reassign OwnerId and go through Touch() so the
    // audit trail and concurrency token reflect the change.
    [TestMethod]
    public void ChangeOwner_UpdatesOwnerIdAndTouchesEntity()
    {
        // Given
        var entity = new TestOwnedEntity(Guid.NewGuid());
        var newOwnerId = Guid.NewGuid();
        var modifiedById = Guid.NewGuid();

        // When
        entity.ChangeOwner(newOwnerId, modifiedById);

        // Then
        Assert.AreEqual(newOwnerId, entity.OwnerId);
        Assert.AreEqual(modifiedById, entity.LastModifiedById);
        Assert.AreEqual(2, entity.ConcurrencyToken);
        Assert.IsNotNull(entity.LastModifiedAt);
    }

    // Why: CatalogEntity overrides OnOwnerChanged to raise
    // CatalogEntityOwnerChangedDomainEvent; every other owned aggregate relies
    // on the default no-op. This proves the hook fires with the correct old
    // and new owner ids so a subclass override can act on them.
    [TestMethod]
    public void ChangeOwner_InvokesOnOwnerChangedHookWithOldAndNewIds()
    {
        // Given
        var oldOwnerId = Guid.NewGuid();
        var entity = new TestOwnedEntity(oldOwnerId);
        var newOwnerId = Guid.NewGuid();

        // When
        entity.ChangeOwner(newOwnerId, modifiedByUserId: null);

        // Then
        Assert.AreEqual((oldOwnerId, newOwnerId), entity.LastOwnerChange);
    }
}
