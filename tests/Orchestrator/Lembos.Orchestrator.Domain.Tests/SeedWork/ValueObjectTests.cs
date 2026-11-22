using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class ValueObjectTests
{
    private sealed class PairValueObject(object? first, object? second) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return first;
            yield return second;
        }
    }

    private sealed class EmptyValueObject : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield break;
        }
    }

    // Why: the previous GetEqualityComponents().Aggregate((x, y) => x ^ y) with
    // no seed threw InvalidOperationException ("Sequence contains no elements")
    // for any value object whose GetEqualityComponents() yields nothing. This
    // is a live landmine — nothing stops a future value object from having zero
    // equality components.
    [TestMethod]
    public void GetHashCode_WithNoEqualityComponents_DoesNotThrowAndIsStable()
    {
        // Given
        var subject = new EmptyValueObject();

        // When
        var first = subject.GetHashCode();
        var second = subject.GetHashCode();

        // Then
        Assert.AreEqual(first, second);
    }

    // Why: baseline equality contract every value object must satisfy.
    [TestMethod]
    public void Equals_WithIdenticalComponents_ReturnsTrue()
    {
        // Given
        var left = new PairValueObject("a", 1);
        var right = new PairValueObject("a", 1);

        // When
        var areEqual = left.Equals(right);

        // Then
        Assert.IsTrue(areEqual);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
    }

    // Why: baseline equality contract every value object must satisfy.
    [TestMethod]
    public void Equals_WithDifferentComponents_ReturnsFalse()
    {
        // Given
        var left = new PairValueObject("a", 1);
        var right = new PairValueObject("a", 2);

        // When
        var areEqual = left.Equals(right);

        // Then
        Assert.IsFalse(areEqual);
    }

    // Why: the previous XOR-based combine was commutative, so swapping two
    // components produced the *same* hash — a real weak-distribution bug.
    // HashCode-based mixing must be order-sensitive.
    [TestMethod]
    public void GetHashCode_WithComponentsSwapped_ProducesDifferentHash()
    {
        // Given
        var original = new PairValueObject("a", "b");
        var swapped = new PairValueObject("b", "a");

        // When
        var originalHash = original.GetHashCode();
        var swappedHash = swapped.GetHashCode();

        // Then
        Assert.AreNotEqual(originalHash, swappedHash);
    }
}
