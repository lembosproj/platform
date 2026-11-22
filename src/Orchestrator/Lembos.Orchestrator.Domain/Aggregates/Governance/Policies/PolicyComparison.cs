namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>How a <see cref="ComparisonRule"/> compares its fact to its value.</summary>
/// <remarks>The ordering comparisons are for a number fact only (<see cref="PolicyFact.Supports"/>).</remarks>
public enum PolicyComparison
{
    Equals = 1,
    NotEquals = 2,
    GreaterThan = 3,
    GreaterThanOrEqual = 4,
    LessThan = 5,
    LessThanOrEqual = 6
}
