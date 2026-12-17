using Lembos.Core.Activity;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Announcements;

/// <summary>
/// What a watching page is told about an aggregate that raised domain events in a commit.
/// </summary>
/// <remarks>
/// <b>The domain events are the registration.</b> An aggregate that raised one has done something worth recording,
/// and a page that shows the aggregate needs to re-read on the same fact. A scan of the change tracker per table, or a
/// map that names some aggregates, would need somebody to remember to extend it for each new type of thing to watch,
/// and only the pages somebody extended it for would hear. So every aggregate announces, because every aggregate
/// raises events (a guard test holds this true). Announcing is one more thing that an event requires, beside the audit
/// entry and the workflow trigger. It is decided at the same point, and by the same type of pure map, as
/// <c>WorkflowTriggerMap</c>.
/// <para>
/// Keyed on the aggregate, not on each event. Several events in one commit make one announcement. It carries the
/// version that the aggregate is at after the commit, which is the version a page re-reads to reach.
/// </para>
/// <para>
/// The only thing particular to an aggregate is which other pages show it: its <see cref="ParentsOf"/>. A type
/// missing from that switch announces on itself and its owner and nowhere else. The result is a page that is a step
/// behind, not a page that is wrong.
/// </para>
/// </remarks>
public static class EntityActivityMap
{
    /// <summary>
    /// What the change tracker knows about a row that the aggregate itself does not: whether it is new in
    /// this commit, gone after it, or was archived before it.
    /// </summary>
    /// <remarks>
    /// Handed in, not looked up, because this layer may not know that a change tracker exists (ADR008).
    /// <paramref name="WasArchived"/> is read from the row's original values. So the aggregate's own
    /// <see cref="IArchivable.IsArchived"/> gives the state after the commit, and this flag gives the state before it.
    /// </remarks>
    public readonly record struct TrackedRow(bool Added, bool Deleted, bool WasArchived)
    {
        public static TrackedRow Unchanged { get; } = new(false, false, false);

        public static TrackedRow New { get; } = new(true, false, false);
    }

    /// <summary>
    /// The announcement for an aggregate that raised events, or null when it raised none.
    /// </summary>
    /// <param name="row">What the change tracker knows about the row that the aggregate itself does not.</param>
    public static EntityActivity? For(Entity raisedBy, TrackedRow row, DateTimeOffset at)
    {
        if (raisedBy.DomainEvents is not { Count: > 0 } events)
            return null;

        // A person's own: announced on their inbox's topic alone (ADR019), never where anybody following the type hears.
        if (raisedBy is Notification)
            return null;

        return new EntityActivity(
            raisedBy.Id,
            events.First().EntityType,
            ChangeOf(raisedBy, row),
            (raisedBy as IAuditableEntity)?.ConcurrencyToken ?? 0,
            at,
            ParentsOf(raisedBy));
    }

    /// <summary>
    /// Whether the aggregate joined or left the active population of its type, or only moved within it.
    /// </summary>
    /// <remarks>
    /// Decided from state, not from the names of the events. Created and deleted come from the row's state in the
    /// change tracker. Archived and restored compare <see cref="IArchivable.IsArchived"/> after the commit with the
    /// row's original value in the tracker. The aggregate says what it is, and Entity Framework says what it was. A
    /// status change that is neither, such as decommissioned, suspended or terminated, changes a row that a list
    /// already shows. It reaches that list through the row's own topic.
    /// </remarks>
    private static string ChangeOf(Entity raisedBy, TrackedRow row)
    {
        if (row.Deleted)
            return EntityChanges.Deleted;

        if (row.Added)
            return EntityChanges.Created;

        if (raisedBy is IArchivable { IsArchived: true } && !row.WasArchived)
            return EntityChanges.Archived;

        if (raisedBy is IArchivable { IsArchived: false } && row.WasArchived)
            return EntityChanges.Restored;

        return EntityChanges.Changed;
    }

    /// <summary>
    /// The entities whose pages show <paramref name="raisedBy"/>, so a change to it is announced on them too.
    /// </summary>
    /// <remarks>
    /// The owner for everything owned, because a group's page lists what it owns. Then, per aggregate, the things it
    /// belongs to. A workflow belongs to what it is about, and each of its group executions belongs to the workflow and
    /// to that subject. This lets a subject's page and a workflow's page each follow their own id and both hear the
    /// work. The list has no duplicates and never holds the aggregate itself, because a page that follows an id must
    /// hear one announcement per commit, not one per reason.
    /// </remarks>
    public static IReadOnlyList<Guid> ParentsOf(Entity raisedBy)
    {
        var parents = new HashSet<Guid>();

        void Add(Guid? id)
        {
            if (id is { } parent && parent != Guid.Empty && parent != raisedBy.Id)
                parents.Add(parent);
        }

        if (raisedBy is IOwnedEntity<Group> owned)
            Add(owned.OwnerId);

        switch (raisedBy)
        {
            case Component component:
                Add(component.SoftwareSystemId);
                Add(component.ParentComponentId);
                Add(component.BlueprintId);
                break;
            case SoftwareSystem system:
                Add(system.BusinessDomainId);
                break;
            case BusinessDomain domain:
                Add(domain.ParentBusinessDomainId);
                break;
            case Api api:
                Add(api.SoftwareSystemId);
                break;
            case Resource resource:
                Add(resource.SoftwareSystemId);
                Add(resource.BlueprintId);
                break;
            // A workflow on what it is about, and each group of it on the workflow too, so a page following either
            // hears every step move.
            case InspectWorkflow inspect:
                Add(inspect.Subject.Id);
                Add(inspect.BlueprintVersionId);
                break;
            case Workflow workflow:
                Add(workflow.Subject.Id);
                break;
            case GroupExecution execution:
                Add(execution.WorkflowId);
                Add(execution.Subject.Id);
                break;
            case SlotInstance slot:
                Add(slot.EnvironmentRef.Id);
                break;
            case WorkloadInstance instance:
                Add(instance.EnvironmentRef.Id);
                Add(instance.SubjectRef.Id);
                break;
            case InstanceSpec spec:
                Add(spec.SubjectRef.Id);
                break;
            case Artifact artifact:
                Add(artifact.ComponentRef.Id);
                break;
            case ExecutionTarget { Generated: { } generated }:
                Add(generated.Parent.Id);
                Add(generated.EnvironmentId);
                break;
            // On its entity, so the Docs tab hears a read start and end.
            case Documentation documentation:
                Add(documentation.Subject.Id);
                break;
            case SourceInterface reading:
                Add(reading.BlueprintId);
                Add(reading.BlueprintVersionId);
                break;
            case Group group:
                Add(group.ParentGroupId);
                break;
            case ServiceAccount account:
                Add(account.OwnerGroupId);
                break;
            case WebhookDelivery delivery:
                Add(delivery.WebhookId);
                break;
        }

        return [.. parents];
    }
}
