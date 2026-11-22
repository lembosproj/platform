namespace Lembos.Core.Versioning;

/// <summary>
/// The one status machine that every versioned artifact shares — blueprint versions, API specs, policy versions,
/// instance specs, environment versions — so "is this version still usable" has the same answer for all of them
/// (ADR004).
/// </summary>
public enum VersionStatus
{
    /// <summary>The only status in which the content can change. Publishing makes a version immutable.</summary>
    Draft = 1,

    /// <summary>Immutable and available to be pinned by an instance.</summary>
    Published = 2,

    /// <summary>
    /// Still resolvable for anything already pinned to it, but should not be newly pinned. Discouraged, not broken.
    /// </summary>
    Deprecated = 3,

    /// <summary>
    /// Must not be used at all. Anything still pinned to it is a finding, not a working configuration.
    /// </summary>
    Withdrawn = 4
}
