namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// The sections a policy draft's readiness names, with the titles of the cards on its version page. A reader finds the
/// card a note is about by its name, and a CLI prints the same words.
/// </summary>
public static class PolicySections
{
    public const string Enforcement = "Enforcement";
    public const string Conditions = "Applies when";
    public const string Rules = "Requires";
    public const string Approval = "Approval";
    public const string ReleaseQueue = "Release queue";
}
