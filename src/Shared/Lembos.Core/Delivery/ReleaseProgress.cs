namespace Lembos.Core.Delivery;

/// <summary>
/// The status of a release as a whole, worked out from its promotions. A list of releases shows it beside each name
/// (ADR015). Not its <see cref="ReleaseStatus"/>, which says only whether its contents are frozen and whether it
/// reached production.
/// </summary>
public enum ReleaseProgress
{
    Draft = 1,

    /// <summary>Ready, and not entered anywhere yet.</summary>
    Ready = 2,

    InProgress = 3,

    /// <summary>Waiting behind another release at a destination, or for a worker to pick up its work.</summary>
    Queued = 4,

    /// <summary>
    /// Due at a stop it cannot start yet — no slot built there, releases frozen or suspended — and nothing else is
    /// running. It goes on by itself once the stop may start. It is not deployed, because its path is not finished.
    /// </summary>
    Waiting = 5,

    /// <summary>Waiting for a person to approve, before a stop deploys or after it has.</summary>
    AwaitingApproval = 6,

    /// <summary>
    /// Deployed at every stop it entered, with nothing left running, wherever its path ends. Its stages show where it
    /// got to.
    /// </summary>
    Deployed = 7,

    /// <summary>
    /// Reached some stops and then stopped, because a stop failed or was rejected. What it ships is on part of its path
    /// only, and its stages show which part.
    /// </summary>
    PartlyDeployed = 8,

    /// <summary>Its latest try at a stop failed, nothing else is running, and it reached no stop before.</summary>
    Failed = 9,

    /// <summary>
    /// Stopped by a decision, such as a plan somebody rejected, before it reached any stop. Not a failure: nothing went
    /// wrong.
    /// </summary>
    Rejected = 10,

    /// <summary>Replaced by a newer release where it waited.</summary>
    Superseded = 11,

    Abandoned = 12
}
