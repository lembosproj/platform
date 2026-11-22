namespace Lembos.Core.Automation;

/// <summary>What a person decides for one policy at a step that waits for approvals (ADR006).</summary>
public enum PolicyDecision
{
    Approve = 1,

    /// <summary>Rejects the step, whatever the decisions for the other policies are.</summary>
    Reject = 2
}
