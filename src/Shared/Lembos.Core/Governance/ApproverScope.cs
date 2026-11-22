namespace Lembos.Core.Governance;

/// <summary>
/// Which group's members may approve work that a policy asks approvals for. It is relative to the work and never names
/// a person (ADR006). The person who asked for the work may never approve it.
/// </summary>
public enum ApproverScope
{
    /// <summary>Members of the group that owns the work, or of any group above it. The default.</summary>
    OwningGroupAndAbove = 1,

    /// <summary>Members of the group that owns the work, and nobody above it.</summary>
    OwningGroup = 2
}
