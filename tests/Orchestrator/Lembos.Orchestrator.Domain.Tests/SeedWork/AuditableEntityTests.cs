using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class AuditableEntityTests
{
    private sealed class TestCreator : Entity
    {
        public TestCreator(Guid id) => Id = id;
    }

    private sealed class TestAuditableEntity : AuditableEntity<TestCreator>
    {
        // EF Core
        public TestAuditableEntity(Guid id) => Id = id;

        // Exercises the protected AuditableEntity(Guid? createdById) constructor
        // that every real aggregate's public constructor delegates to.
        public TestAuditableEntity(Guid? createdById) : base(createdById) { }

        public void TouchPublic(Guid? modifiedByUserId) => Touch(modifiedByUserId);
    }

    // Why: this constructor replaced ~4 duplicated lines
    // (Id = Guid.CreateVersion7(); CreatedAt = ...; CreatedById = ...; ConcurrencyToken = 1;)
    // copy-pasted across every auditable aggregate. If it regresses, every
    // aggregate in the system silently loses its audit trail baseline.
    [TestMethod]
    public void Constructor_WithCreatedById_SetsIdCreatedAtAndVersion()
    {
        // Given
        Guid? createdById = Guid.NewGuid();

        // When
        var entity = new TestAuditableEntity(createdById);

        // Then
        Assert.AreNotEqual(Guid.Empty, entity.Id);
        Assert.AreEqual(createdById, entity.CreatedById);
        Assert.AreEqual(1, entity.ConcurrencyToken);
        Assert.IsGreaterThan(DateTimeOffset.MinValue, entity.CreatedAt);
    }

    // Why: Touch() is the single mutation hook every write method calls —
    // if it stops bumping Version, EF Core's optimistic-concurrency check
    // silently stops protecting concurrent writes.
    [TestMethod]
    public void Touch_SetsLastModifiedAtAndBy_AndIncrementsVersion()
    {
        // Given
        var entity = new TestAuditableEntity(Guid.NewGuid());
        var modifiedBy = Guid.NewGuid();
        var initialVersion = entity.ConcurrencyToken;

        // When
        entity.TouchPublic(modifiedBy);

        // Then
        Assert.IsNotNull(entity.LastModifiedAt);
        Assert.AreEqual(modifiedBy, entity.LastModifiedById);
        Assert.AreEqual(initialVersion + 1, entity.ConcurrencyToken);
    }

    // Why: every mutation on an aggregate must contribute its own increment —
    // Version must never be reset or overwritten by a later Touch() call.
    [TestMethod]
    public void Touch_CalledTwice_IncrementsVersionEachTime()
    {
        // Given
        var entity = new TestAuditableEntity(Guid.NewGuid());

        // When
        entity.TouchPublic(Guid.NewGuid());
        entity.TouchPublic(Guid.NewGuid());

        // Then
        Assert.AreEqual(2, entity.ConcurrencyToken);
    }

    // Why: system-initiated mutations (no acting user) must be representable —
    // LastModifiedById must accept and store null, not retain a stale value.
    [TestMethod]
    public void Touch_WithNullModifier_ClearsLastModifiedById()
    {
        // Given
        var entity = new TestAuditableEntity(Guid.NewGuid());
        entity.TouchPublic(Guid.NewGuid());

        // When
        entity.TouchPublic(null);

        // Then
        Assert.IsNull(entity.LastModifiedById);
    }
}
