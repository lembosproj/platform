namespace Lembos.Core.Automation;

/// <summary>Which type of orchestrated work a workflow is: what its groups and steps are made of (ADR012).</summary>
public enum WorkflowType
{
    /// <summary>
    /// Builds what a blueprint version describes at an instance: a resource's, or an environment level's.
    /// </summary>
    Provision = 1,

    /// <summary>
    /// Deploys what a release ships at its instances: a component's or a resource's release along its path, or a
    /// component's rollback.
    /// </summary>
    Release = 2,

    /// <summary>
    /// Destroys what exists at instances and ends them: a component's or a resource's placement, or an environment.
    /// </summary>
    Teardown = 3,

    /// <summary>
    /// Empties a slot: waits for what is deployed there to leave, then tears the slot down unless it is kept.
    /// </summary>
    Drain = 4,

    /// <summary>
    /// Asks whether what exists at a component's or a resource's instance is still what its tool left there. It
    /// changes nothing.
    /// </summary>
    DriftCheck = 5,

    /// <summary>Plans what publishing a draft version would change at each built level. It changes nothing.</summary>
    DraftVersionPreview = 6,

    /// <summary>
    /// Whether the platform can reach a target, a credential's uses, or a blueprint version's artifacts.
    /// </summary>
    CheckConnection = 7,

    /// <summary>Reads what a draft's Terraform module takes and publishes, and imports it where asked.</summary>
    InspectModule = 8,

    /// <summary>Reads what a draft's Helm chart takes, and imports it where asked.</summary>
    InspectChart = 9
}
