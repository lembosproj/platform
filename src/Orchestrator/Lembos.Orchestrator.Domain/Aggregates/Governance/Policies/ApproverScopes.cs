using Lembos.Core.Governance;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>Where a person stands toward the group that owns a piece of work.</summary>
public enum OwnerStanding
{
    /// <summary>In neither the owning group nor any group above it.</summary>
    Outside = 0,

    /// <summary>In a group above the owning group, and not in the owning group itself.</summary>
    GroupAbove = 1,

    /// <summary>In the owning group.</summary>
    OwningGroup = 2
}

/// <summary>What each <see cref="ApproverScope"/> admits, and how it is said (ADR006).</summary>
public static class ApproverScopes
{
    /// <summary>Whether a person with this <paramref name="standing"/> toward the work's owner is admitted.</summary>
    public static bool Admits(this ApproverScope scope, OwnerStanding standing) => scope switch
    {
        ApproverScope.OwningGroup => standing == OwnerStanding.OwningGroup,
        _ => standing is OwnerStanding.OwningGroup or OwnerStanding.GroupAbove
    };

    /// <summary>The groups the scope draws from, as a reader says them: "the group that owns this work".</summary>
    public static string Groups(this ApproverScope scope) => scope switch
    {
        ApproverScope.OwningGroup => "the group that owns this work",
        _ => "the group that owns this work or a group above it"
    };
}
