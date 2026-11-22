namespace Lembos.Core.Delivery;

/// <summary>Whether a matching rule admits a workload to an environment or keeps it out.</summary>
/// <remarks>
/// A deny does not win because it is a deny: the single most specific rule decides, as between two allows (ADR005).
/// </remarks>
public enum PlacementMode
{
    Allow = 1,

    /// <remarks>
    /// A narrow deny keeps one workload out of an environment that a broad rule admits, such as every domain except
    /// payments. Without it, the broad rule would have to be replaced by a list of everything else, which goes stale
    /// when a team is added.
    /// </remarks>
    Deny = 2
}
