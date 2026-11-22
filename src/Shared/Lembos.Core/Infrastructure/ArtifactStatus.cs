namespace Lembos.Core.Infrastructure;

public enum ArtifactStatus
{
    /// <summary>Retrievable and permitted to deploy.</summary>
    Available = 1,

    /// <summary>Blocked from deployment by a decision — a disclosed CVE, a leaked secret, a bad build.</summary>
    Quarantined = 2,

    /// <summary>
    /// No longer retrievable. This is observed, not decided: the registry garbage-collected it, or its repository was
    /// removed. It is separate from Quarantined so that a retention policy deleting an old image does not look like a
    /// security finding.
    /// </summary>
    Unavailable = 3
}
