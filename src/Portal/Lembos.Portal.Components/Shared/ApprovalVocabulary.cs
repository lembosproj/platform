using Lembos.Core.Governance;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How the Portal words the people a policy asks for approval: the groups that its scope draws them from (ADR006). In
/// every scope, only people who hold the approve permission can approve, and never the person who asked for the work.
/// </summary>
public static class ApprovalVocabulary
{
    /// <summary>
    /// The groups a scope draws approvers from, written as the end of a sentence: "from the group that owns the work".
    /// </summary>
    public static string ScopeGroups(string? scope) => scope == nameof(ApproverScope.OwningGroup)
        ? "from the group that owns the work"
        : "from the group that owns the work or a group above it";

    /// <summary>How the policy editor offers the scopes, with the default first.</summary>
    public static IReadOnlyList<(string Value, string Label)> Scopes { get; } =
    [
        (nameof(ApproverScope.OwningGroupAndAbove), "The owning group or a group above it"),
        (nameof(ApproverScope.OwningGroup), "The owning group only")
    ];

    /// <summary>What one policy asks: "2 approvers from the group that owns the work".</summary>
    public static string Asks(int required, string? scope) =>
        $"{(required == 1 ? "1 approver" : $"{required} approvers")} {ScopeGroups(scope)}";
}
