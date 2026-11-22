namespace Lembos.Core.Governance;

/// <summary>
/// What a policy is about. Evaluation does not read it. It is a label for grouping and reporting, so the set can grow
/// without changing how any rule fires.
/// </summary>
public enum PolicyCategory
{
    Generic = 1,
    ReleaseGuard = 2,
    ChangeWindow = 3,
    DependencyRisk = 4,
    RollbackAndRecovery = 5,
    EnvironmentLifecycle = 6,
    ExecutionTargetEligibility = 7,
    ResourceQuotaAndCost = 8,
    DriftReconciliation = 9,
    SecretAndConfigCompliance = 10,
    DataGovernance = 11,
    RuntimeSecurityPosture = 12
}
