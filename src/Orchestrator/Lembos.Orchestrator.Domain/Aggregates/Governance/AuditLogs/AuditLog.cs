using System.Text.Json;
using System.Text.Json.Serialization;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;

/// <summary>
/// One entry per domain event: who did what, when, and what changed. <see cref="PayloadType"/> is the event's CLR full
/// name, so <see cref="Payload"/> can be read back as the concrete event.
/// </summary>
public class AuditLog : Entity
{
    public const int DescriptionMaxLength = 512;
    public const int EntityNameMaxLength = 256;

    /// <summary>
    /// The id that the entries recording retention are written under, as the entity they are about.
    /// </summary>
    /// <remarks>
    /// Reserved in the low range the built-in principals use, so it cannot collide with a generated id.
    /// </remarks>
    public static readonly Guid TrailId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    public Guid EntityId { get; private set; }
    public string EntityType { get; private set; } = null!;

    /// <summary>
    /// The entity's name when this happened, so the entry still names it after it is renamed or removed. Null where
    /// neither the entity nor the event carries a name, such as a workflow or a step.
    /// </summary>
    public string? EntityName { get; private set; }

    public string EventName { get; private set; } = null!;

    /// <summary>
    /// The event's own sentence, as <see cref="IDomainEvent.Describe"/> wrote it at the time. It is never recomputed
    /// from <see cref="Payload"/>, because an entry is evidence.
    /// </summary>
    public string? Description { get; private set; }

    public DateTimeOffset Timestamp { get; private set; }
    public Guid? ActorId { get; private set; }
    public virtual Principal? Actor { get; private set; }

    /// <summary>
    /// The service account that made the request for <see cref="Actor"/>, such as the AI Agent Runner. Null when the
    /// actor made it themselves.
    /// </summary>
    public Guid? ActingAccountId { get; private set; }
    public virtual Principal? ActingAccount { get; private set; }

    public string? CorrelationId { get; private set; }
    /// <summary>The event's own fields, serialized with <see cref="PayloadJson"/>.</summary>
    public string? Payload { get; private set; }
    public string? PayloadType { get; private set; }

    /// <summary>How <see cref="Payload"/> is written and read back.</summary>
    /// <remarks>
    /// Enums are written by name, so renumbering an enum cannot change what an old entry says. Numbers are refused on
    /// read, so an entry written another way fails instead of being misread.
    /// </remarks>
    public static JsonSerializerOptions PayloadJson { get; } = new()
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    // EF Core
    protected AuditLog() { }

    public AuditLog(
        Guid entityId,
        string entityType,
        string eventName,
        Guid? actorId,
        string? correlationId,
        string? payload = null,
        string? payloadType = null,
        string? description = null,
        string? entityName = null,
        Guid? actingAccountId = null)
    {
        if (string.IsNullOrWhiteSpace(eventName))
            throw new OrchestratorDomainException("Event name is required.");

        Id = Guid.CreateVersion7();
        EntityId = entityId;
        EntityType = entityType ?? string.Empty;
        EventName = eventName;
        Timestamp = DateTimeOffset.UtcNow;
        ActorId = actorId;
        ActingAccountId = actingAccountId;
        CorrelationId = correlationId;
        Payload = payload;
        PayloadType = payloadType;
        Description = Fit(description, DescriptionMaxLength);
        EntityName = Fit(entityName, EntityNameMaxLength);
    }

    // ── Retention ──

    /// <summary>
    /// Whether retention may remove this entry: it was recorded before <paramref name="cutoff"/>. An entry recorded
    /// exactly at the cutoff is kept.
    /// </summary>
    public bool IsPastRetention(DateTimeOffset cutoff) => Timestamp < cutoff;

    /// <summary>
    /// The entity types whose entries are removed by age alone, whatever the floor: workflows (releases among them)
    /// with their group executions, and artifacts.
    /// </summary>
    /// <remarks>
    /// One of each is made per piece of work or per build, with a few entries each, so none reaches the floor. A floor
    /// over them would keep every entry they write, and they write most of the trail. The sweep's SQL reads this list
    /// too, so the query and this rule cannot differ.
    /// </remarks>
    public static readonly IReadOnlyList<string> FloorExempt =
        [AutomationEntityTypes.Workflow, AutomationEntityTypes.GroupExecution, InfrastructureEntityTypes.Artifact];

    /// <summary>
    /// Whether the floor keeps this entry whatever its age: it is among the newest <paramref name="keepPerEntity"/>
    /// of its entity, and its entity type is not in <see cref="FloorExempt"/>.
    /// </summary>
    /// <param name="newerOfItsEntity">How many entries of the same entity were recorded after this one.</param>
    public bool IsKeptByFloor(int newerOfItsEntity, int keepPerEntity) =>
        keepPerEntity > 0 && !FloorExempt.Contains(EntityType) && newerOfItsEntity < keepPerEntity;

    /// <summary>
    /// Allows a batch to be removed under the retention policy, and raises one entry that says how many went and under
    /// which cutoff.
    /// </summary>
    /// <remarks>
    /// Refused whole if any entry is not past <paramref name="keptFor"/> or is kept by the floor. The age and the
    /// floor are the Orchestrator's own rules, so such a batch is a defect in whoever assembled it, and removing part
    /// of it would hide that. The record is raised on the newest entry of the batch, so it goes into the same commit
    /// as the removal.
    /// </remarks>
    /// <param name="newerOfItsEntity">
    /// For each entry, how many entries of the same entity were recorded after it. The count need not go past
    /// <paramref name="keepPerEntity"/>.
    /// </param>
    /// <param name="keepPerEntity">
    /// How many of each entity's newest entries are kept whatever their age, except for the types in
    /// <see cref="FloorExempt"/>. Zero for none.
    /// </param>
    /// <returns>How many went. None for an empty batch, which a retried sweep finds; it records nothing.</returns>
    public static int RemovePastRetention(
        IReadOnlyCollection<AuditLog> batch,
        IReadOnlyDictionary<Guid, int> newerOfItsEntity,
        TimeSpan keptFor,
        DateTimeOffset now,
        int keepPerEntity,
        Guid? removedById)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(newerOfItsEntity);
        ArgumentOutOfRangeException.ThrowIfNegative(keepPerEntity);

        if (keptFor <= TimeSpan.Zero)
        {
            throw new OrchestratorDomainException(
                "Audit retention is off, so no entry is due: every entry is kept.");
        }

        if (batch.Count == 0)
            return 0;

        var cutoff = Retention.Cutoff(keptFor, now);

        if (batch.FirstOrDefault(entry => !entry.IsPastRetention(cutoff)) is { } early)
        {
            throw new OrchestratorDomainException(
                $"Audit entry {early.Id} is not due for removal under \"{Retention.Describe(keptFor)}\": it was "
                + $"recorded at {early.Timestamp:O}, and only an entry recorded before {cutoff:O} is.");
        }

        if (batch.FirstOrDefault(entry =>
                entry.IsKeptByFloor(newerOfItsEntity.GetValueOrDefault(entry.Id), keepPerEntity)) is { } kept)
        {
            throw new OrchestratorDomainException(
                $"Audit entry {kept.Id} is among the newest {keepPerEntity} of its {kept.EntityType}, which retention "
                + "keeps whatever their age.");
        }

        batch.MaxBy(entry => entry.Timestamp)!.RaiseDomainEvent(new AuditEntriesRemovedDomainEvent(
            TrailId, batch.Count, cutoff, Retention.Describe(keptFor), keepPerEntity, removedById));

        return batch.Count;
    }

    private static string? Fit(string? value, int length) =>
        string.IsNullOrWhiteSpace(value) ? null
        : value.Length <= length ? value
        : value[..(length - 1)] + "…";
}
