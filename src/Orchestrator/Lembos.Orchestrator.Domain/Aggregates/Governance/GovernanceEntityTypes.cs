namespace Lembos.Orchestrator.Domain.Aggregates.Governance;

/// <summary>
/// Canonical kebab-case type identifiers for the Governance aggregates, as they appear in
/// <see cref="SeedWork.EntityRef.Type"/> and <see cref="SeedWork.IDomainEvent.EntityType"/>.
/// </summary>
public static class GovernanceEntityTypes
{
    public const string Policy = "policy";

    public const string AuditLog = "audit-log";
}
