using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class EntityTests
{
    private sealed class TestEntity : Entity
    {
        public TestEntity(Guid id) => Id = id;

        public void RaiseTestEvent(IDomainEvent domainEvent) => RaiseDomainEvent(domainEvent);
    }

    private sealed class OtherTestEntity : Entity
    {
        public OtherTestEntity(Guid id) => Id = id;
    }

    private sealed record TestDomainEvent(string EventName) : IDomainEvent
    {
        public Guid EntityId => Guid.Empty;
        public string EntityType => "test-entity";
        public string Describe() => $"Test event {EventName} raised";
    }

    // Why: baseline identity-equality contract — two entities of the same
    // runtime type with the same persisted Id are the same conceptual entity.
    [TestMethod]
    public void Equals_WithSameIdAndType_ReturnsTrue()
    {
        // Given
        var id = Guid.NewGuid();
        var left = new TestEntity(id);
        var right = new TestEntity(id);

        // When
        var areEqual = left.Equals(right);

        // Then
        Assert.IsTrue(areEqual);
        Assert.IsTrue(left == right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
    }

    // Why: entity equality is identity-based, not value-based — a different Id
    // must never compare equal even for the same runtime type.
    [TestMethod]
    public void Equals_WithDifferentId_ReturnsFalse()
    {
        // Given
        var left = new TestEntity(Guid.NewGuid());
        var right = new TestEntity(Guid.NewGuid());

        // When
        var areEqual = left.Equals(right);

        // Then
        Assert.IsFalse(areEqual);
        Assert.IsTrue(left != right);
    }

    // Why: two different aggregate types must never be considered the same
    // entity even if a (mistaken) shared Id collides.
    [TestMethod]
    public void Equals_WithSameIdButDifferentType_ReturnsFalse()
    {
        // Given
        var id = Guid.NewGuid();
        var left = new TestEntity(id);
        var right = new OtherTestEntity(id);

        // When
        var areEqual = left.Equals(right);

        // Then
        Assert.IsFalse(areEqual);
    }

    // Why: reference equality must still hold for a transient (unsaved) entity
    // compared against itself, even though Id == Guid.Empty short-circuits the
    // Id-based comparison below.
    [TestMethod]
    public void Equals_SameTransientInstance_ReturnsTrue()
    {
        // Given
        var transient = new TestEntity(Guid.Empty);

        // When
        var areEqual = transient.Equals(transient);

        // Then
        Assert.IsTrue(areEqual);
    }

    // Why: both entities are unsaved (Id == Guid.Empty). Even though they're
    // the same runtime type, transient entities must never compare equal to a
    // *different* instance — only reference equality (or a real, shared,
    // non-empty Id) counts. This is existing, slightly counterintuitive
    // behavior worth locking in explicitly so a future change doesn't
    // silently flip it.
    [TestMethod]
    public void Equals_TwoDifferentTransientInstances_ReturnsFalse()
    {
        // Given
        var left = new TestEntity(Guid.Empty);
        var right = new TestEntity(Guid.Empty);

        // When
        var areEqual = left.Equals(right);

        // Then
        Assert.IsFalse(areEqual);
    }

    // Why: domain events are the mechanism handlers rely on to react to state
    // changes — ClearDomainEvents must fully drain the queue after dispatch.
    [TestMethod]
    public void AddDomainEvent_ThenClearDomainEvents_RemovesAllEvents()
    {
        // Given
        var entity = new TestEntity(Guid.NewGuid());
        entity.RaiseTestEvent(new TestDomainEvent("first"));
        entity.RaiseTestEvent(new TestDomainEvent("second"));
        Assert.AreEqual(2, entity.DomainEvents?.Count);

        // When
        entity.ClearDomainEvents();

        // Then
        Assert.AreEqual(0, entity.DomainEvents?.Count);
    }

    // Why: RemoveDomainEvent is used to retract a single previously-raised
    // event without clearing unrelated ones raised in the same operation.
    [TestMethod]
    public void RemoveDomainEvent_RemovesOnlyThatEvent()
    {
        // Given
        var entity = new TestEntity(Guid.NewGuid());
        var first = new TestDomainEvent("first");
        var second = new TestDomainEvent("second");
        entity.RaiseTestEvent(first);
        entity.RaiseTestEvent(second);

        // When
        entity.RemoveDomainEvent(first);

        // Then
        Assert.AreEqual(1, entity.DomainEvents?.Count);
        Assert.AreSame(second, entity.DomainEvents!.Single());
    }
}
