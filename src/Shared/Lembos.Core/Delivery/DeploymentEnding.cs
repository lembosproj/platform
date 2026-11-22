namespace Lembos.Core.Delivery;

/// <summary>How a deployment stopped being the one deployed at its instance.</summary>
public enum DeploymentEnding
{
    Replaced = 1,

    /// <summary>A rollback reversed it by deploying an earlier one again.</summary>
    RolledBack = 2,

    /// <summary>A teardown removed it, and nothing is deployed in its place.</summary>
    Decommissioned = 3
}
