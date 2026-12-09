using Lembos.Core.Delivery;
using Lembos.Core.Governance;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// The facts that every intent asked at a phase is supplied with, and the one value each always has there.
/// </summary>
/// <remarks>
/// Before teardown is asked only of work that destroys, and a release only ever applies (ADR015). Written once, so the
/// evaluation that supplies these facts and a draft's readiness that reads them cannot disagree.
/// </remarks>
public static class PolicyPhaseFacts
{
    public static IReadOnlyList<(PolicyFact Fact, string Value)> FixedAt(PolicyEvaluationPhase phase) => phase switch
    {
        PolicyEvaluationPhase.BeforeTeardown => [(PolicyFact.InstanceOperation, PolicyFact.ValueOf(InstanceOperation.Destroy))],
        PolicyEvaluationPhase.OnRelease => [(PolicyFact.InstanceOperation, PolicyFact.ValueOf(InstanceOperation.Apply))],
        _ => []
    };

    /// <summary>Whether work of <paramref name="operation"/> is asked at <paramref name="phase"/> at all.</summary>
    public static bool Asks(PolicyEvaluationPhase phase, InstanceOperation operation) =>
        FixedAt(phase).All(fixedFact => fixedFact.Fact != PolicyFact.InstanceOperation
                                        || fixedFact.Value == PolicyFact.ValueOf(operation));
}
