using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>Writing <see cref="Policy"/>. Reading it is <see cref="IPolicyReader"/>, which this extends.</summary>
public interface IPolicyRepository : IRepository<Policy>, IPolicyReader
{
    Policy Add(Policy policy);
    void Update(Policy policy);
}

/// <summary>Reading <see cref="Policy"/> without the means to change it.</summary>
/// <remarks>
/// Evaluation takes this, including the evaluation a walk preview runs for promotion-time policy. That is a query and
/// must not be able to write (ADR008).
/// </remarks>
public interface IPolicyReader
{
    Task<Policy?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Policy?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);

    /// <summary>
    /// Every policy that could fire in <paramref name="phase"/>, with its versions loaded. Filtered by phase and status
    /// only: scope is <see cref="Policy.AppliesTo"/>'s job, so the rule has one definition.
    /// </summary>
    Task<IReadOnlyList<Policy>> GetActiveForPhaseAsync(
        PolicyEvaluationPhase phase,
        CancellationToken ct = default);

    /// <summary>
    /// Loads a policy version on its own, so what a recorded <c>PolicyEvaluation</c> enforced can be read without the
    /// policy's whole history.
    /// </summary>
    Task<PolicyVersion?> GetVersionByIdAsync(Guid policyVersionId, CancellationToken ct = default);
}
