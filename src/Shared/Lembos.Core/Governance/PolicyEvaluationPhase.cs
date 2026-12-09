namespace Lembos.Core.Governance;

public enum PolicyEvaluationPhase
{
    OnPlan = 1,
    BeforeDeploy = 2,
    OnRelease = 3,
    BeforeTeardown = 4
}
