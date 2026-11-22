using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;

/// <summary>
/// Retention removed a batch of entries (ADR003): the record of where the trail now starts.
/// </summary>
/// <param name="Cutoff">Every entry that went was recorded before this.</param>
/// <param name="Policy">The retention age, as <see cref="Retention.Describe"/> wrote it at the time.</param>
/// <param name="KeptPerEntity">
/// How many of each entity's newest entries the policy keeps whatever their age, except for a workflow's, a group
/// execution's or an artifact's. Zero where it keeps none.
/// </param>
/// <param name="RemovedById">Who asked: the sweep's service account.</param>
public record AuditEntriesRemovedDomainEvent(
    Guid EntityId,
    int Count,
    DateTimeOffset Cutoff,
    string Policy,
    int KeptPerEntity,
    Guid? RemovedById) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.AuditLog;
    public string EventName => "audit-entries-removed";

    public string Describe()
    {
        var sentence = $"Removed {EventWording.Count(Count, "entry", "entries")} recorded before {Moment(Cutoff)}; "
                       + $"{char.ToLowerInvariant(Policy[0])}{Policy[1..]}";

        return KeptPerEntity > 0
            ? $"{sentence}, though each entity but a workflow, group execution or artifact keeps its newest "
              + Number(KeptPerEntity)
            : sentence;
    }
}
