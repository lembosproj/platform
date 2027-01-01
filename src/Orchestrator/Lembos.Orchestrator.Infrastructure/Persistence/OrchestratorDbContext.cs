using System.Diagnostics;
using System.Text.Json;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.Application.Automation.Triggers;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Infrastructure.Persistence;

/// <summary>The Orchestrator's write model.</summary>
public class OrchestratorDbContext(DbContextOptions<OrchestratorDbContext> options)
    : DbContext(options), IUnitOfWork, IWorkflowTriggerContext, IDataProtectionKeyContext,
        IEntityActivitySource, IExpectedConcurrencyToken, IAuditActor
{
    /// <summary>The Data Protection key ring, which here protects execution-target credentials.</summary>
    /// <remarks>
    /// In the database, as Identity's is, because the keys must survive. A ring lost with the pod, or evicted from a
    /// cache, makes every stored credential unreadable.
    /// </remarks>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    // ── Catalog ──
    public DbSet<BusinessDomain> BusinessDomains => Set<BusinessDomain>();
    public DbSet<SoftwareSystem> SoftwareSystems => Set<SoftwareSystem>();
    public DbSet<Component> Components => Set<Component>();
    public DbSet<Api> Apis => Set<Api>();
    public DbSet<ApiSpecVersion> ApiSpecVersions => Set<ApiSpecVersion>();
    public DbSet<Resource> Resources => Set<Resource>();

    // ── Infrastructure ──
    public DbSet<Blueprint> Blueprints => Set<Blueprint>();
    public DbSet<BlueprintVersion> BlueprintVersions => Set<BlueprintVersion>();
    public DbSet<Artifact> Artifacts => Set<Artifact>();
    public DbSet<ExecutionTarget> ExecutionTargets => Set<ExecutionTarget>();
    public DbSet<Credential> Credentials => Set<Credential>();
    public DbSet<SourceInterface> SourceInterfaces => Set<SourceInterface>();
    public DbSet<Documentation> Documentation => Set<Documentation>();

    // ── Organization ──
    /// <summary>
    /// Every principal, people and machines. Audit navigations land here, so a query that wants only people should use
    /// <see cref="Users"/>.
    /// </summary>
    public DbSet<Principal> Principals => Set<Principal>();

    public DbSet<User> Users => Set<User>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationDestination> NotificationDestinations => Set<NotificationDestination>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();

    // ── Delivery ──
    public DbSet<DeliveryEnvironment> Environments => Set<DeliveryEnvironment>();
    public DbSet<EnvironmentVersion> EnvironmentVersions => Set<EnvironmentVersion>();
    public DbSet<Instance> Instances => Set<Instance>();
    public DbSet<SlotInstance> SlotInstances => Set<SlotInstance>();
    public DbSet<FoundationInstance> FoundationInstances => Set<FoundationInstance>();
    public DbSet<InstanceSpec> InstanceSpecs => Set<InstanceSpec>();
    public DbSet<InstanceSpecVersion> InstanceSpecVersions => Set<InstanceSpecVersion>();
    public DbSet<WorkloadInstance> WorkloadInstances => Set<WorkloadInstance>();
    public DbSet<StateFile> StateFiles => Set<StateFile>();

    // ── Governance ──
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<PolicyVersion> PolicyVersions => Set<PolicyVersion>();
    public DbSet<PlacementRule> PlacementRules => Set<PlacementRule>();
    public DbSet<AuditLog> AuditLog => Set<AuditLog>();

    // ── Automation ──
    public DbSet<Workflow> Workflows => Set<Workflow>();
    public DbSet<GroupExecution> GroupExecutions => Set<GroupExecution>();
    public DbSet<Webhook> Webhooks => Set<Webhook>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    // ── Execution ──
    //
    // Not a domain concern and deliberately not modelled as one: a trigger is a handoff between this
    // service's commit and Temporal, with no invariant, no lifecycle and nothing the business would
    // recognise. It lives on the context because it has to share the transaction, and its shape is owned by
    // the package that dispatches it.
    public DbSet<WorkflowTrigger> WorkflowTriggers => Set<WorkflowTrigger>();

    /// <remarks>
    /// SQLite cannot sort or compare <see cref="DateTimeOffset"/> in SQL, so under SQLite these columns are stored as
    /// binary. Matched by provider name, so Infrastructure does not depend on the SQLite package.
    /// </remarks>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            configurationBuilder.Properties<DateTimeOffset>()
                .HaveConversion<DateTimeOffsetToBinaryConverter>();
        }

        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Value objects stored inside converted JSON columns, never as tables. Without this EF's
        // conventions discover them through the AsReadOnly() properties and try to give them keys.
        modelBuilder.Ignore<Core.Authorization.Permission>();
        modelBuilder.Ignore<Domain.Aggregates.EntityLink>();
        modelBuilder.Ignore<Domain.Aggregates.Catalog.CatalogDependency>();
        modelBuilder.Ignore<PolicyRule>();
        modelBuilder.Ignore<PolicyFact>();
        modelBuilder.Ignore<SlotDimension>();
        modelBuilder.Ignore<Domain.Aggregates.SecretReference>();
        modelBuilder.Ignore<EnvironmentOutput>();
        modelBuilder.Ignore<SlotDefinition>();
        modelBuilder.Ignore<PolicyEvaluation>();

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrchestratorDbContext).Assembly);

        // Explicit, because the scan above cannot find it: the configuration lives in the package that owns
        // the table, which is the point — the dispatcher's claim is raw SQL naming these columns, so a
        // service free to map them differently would compile, migrate, and then fail on a statement it never
        // wrote.
        modelBuilder.AddWorkflowTriggers();

        ConfigureDomainAssignedKeys(modelBuilder);
    }

    /// <summary>
    /// Marks every <see cref="Guid"/> primary key as set by the domain, never generated by the store.
    /// </summary>
    /// <remarks>
    /// Every entity sets <c>Id = Guid.CreateVersion7()</c> in its constructor. With EF's default, a new child under an
    /// already saved parent has its key set, so EF takes it as existing and issues an UPDATE that changes nothing.
    /// Applied to the whole model, because a per-configuration setting would be forgotten on the next aggregate.
    /// </remarks>
    private static void ConfigureDomainAssignedKeys(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var key in entityType.GetDeclaredKeys())
            {
                foreach (var property in key.Properties.Where(property => property.ClrType == typeof(Guid)))
                    property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
            }
        }
    }

    /// <summary>
    /// Turns every raised domain event into an audit entry and, where it implies work, a workflow trigger. Then it
    /// commits all three in one transaction.
    /// </summary>
    /// <remarks>
    /// Doing this here rather than in a handler means a change cannot commit without its audit entries and triggers,
    /// and neither can outlive a rolled-back change (ADR003, ADR007). <see cref="WorkflowTriggerMap"/> is a pure
    /// function, so nothing arbitrary runs on the way to a commit. A progress event (<see cref="IProgressEvent"/>)
    /// writes no entry, but it is still announced and still read by the trigger map. Each entry stores the event's own
    /// sentence once, and it is never recomputed.
    /// </remarks>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        // What the tracker knows is read beside the entity because the events do not carry it: whether a
        // row is new in this commit, or was archived before it, is what tells a list page that a row arrived
        // or left.
        var raised = ChangeTracker.Entries<Entity>()
            .Where(entry => entry.Entity.DomainEvents is { Count: > 0 })
            .Select(entry => (entry.Entity, Row: TrackedRowOf(entry)))
            .ToList();

        var raisedBy = raised.Select(entry => entry.Entity).ToList();

        // Resolved once for the whole save: every entry written here belongs to the same request, so they
        // share a correlation id by construction rather than by each one asking again.
        var correlationId = ResolveCorrelationId();

        // One sync per aggregate per commit. Several events in one transaction routinely oblige the same
        // convergent workflow — renaming a person and changing their address, or assigning a role and
        // archiving them — and each says "make Identity match this user", which is one piece of work however
        // many facts asked for it. Left alone they would become two rows in one partition, dispatched one
        // after the other, the second finding nothing left to do.
        //
        // Deduplicated here rather than in the map, because the map sees one event at a time and this is a
        // property of the commit. Audit entries are deliberately not deduplicated: two facts happened, and
        // both belong in the trail.
        //
        // The same work is the same workflow, partition and argument: two deliveries owed to one destination in one
        // commit share a partition, so they are sent in order, and are two pieces of work all the same.
        var owed = new HashSet<(string WorkflowType, string PartitionKey, string Payload)>();

        // Every notifying event, not one per partition: each says something different to somebody, and a subject's
        // are delivered together, in order, by one trigger (ADR019).
        var notifying = new Dictionary<string, List<Guid>>(StringComparer.Ordinal);

        // Every publishing event, progress included — a group starting writes no entry — each under an id of its own
        // and the moment it happened, a subject's together and in order (ADR020).
        var publishing = new Dictionary<string, List<OwedWebhookEventDto>>(StringComparer.Ordinal);
        var publishedAt = DateTimeOffset.UtcNow;

        foreach (var entity in raisedBy)
        {
            var actorId = _actingAs ?? ResolveActorId(entity);
            var entityName = NameOf(entity);

            foreach (var domainEvent in entity.DomainEvents!)
            {
                AuditLog? recorded = null;

                if (domainEvent is not IProgressEvent)
                {
                    var entry = new AuditLog(
                        entityId: domainEvent.EntityId,
                        entityType: domainEvent.EntityType,
                        eventName: domainEvent.EventName,
                        actorId: domainEvent is AuditEntriesRemovedDomainEvent removed ? removed.RemovedById : actorId,
                        correlationId: correlationId,
                        payload: JsonSerializer.Serialize(
                            domainEvent, domainEvent.GetType(), Domain.Aggregates.Governance.AuditLogs.AuditLog.PayloadJson),
                        payloadType: domainEvent.GetType().FullName,
                        description: domainEvent.Describe(),
                        entityName: entityName ?? domainEvent.EntityName,
                        actingAccountId: _actingAccount);
                    AuditLog.Add(entry);
                    recorded = entry;

                    if (NotificationMap.For(domainEvent).Count > 0)
                    {
                        var partition = NotificationMap.PartitionFor(domainEvent);

                        if (!notifying.TryGetValue(partition, out var entries))
                            notifying[partition] = entries = [];

                        entries.Add(entry.Id);
                    }
                }

                if (WebhookEventMap.For(domainEvent) is { Count: > 0 } cues)
                {
                    var partition = WebhookEventMap.PartitionFor(domainEvent);

                    if (!publishing.TryGetValue(partition, out var events))
                        publishing[partition] = events = [];

                    events.AddRange(cues.Select(cue => new OwedWebhookEventDto(
                        Guid.CreateVersion7(), recorded?.Timestamp ?? publishedAt, cue, recorded?.Id)));
                }

                if (domainEvent is InboxChangedDomainEvent inbox)
                    _inboxes.Add(inbox.RecipientId);

                // The same correlation id as the audit entry beside it, so the workflow this eventually
                // starts reports under the trace that owed it — minutes later, in a process with no request
                // of its own to inherit one from.
                if (WorkflowTriggerMap.For(domainEvent, correlationId) is { } trigger
                    && owed.Add((trigger.WorkflowType, trigger.PartitionKey, trigger.Payload)))
                {
                    WorkflowTriggers.Add(trigger);
                }
            }
        }

        foreach (var (partition, entries) in notifying)
            WorkflowTriggers.Add(NotificationMap.Trigger(partition, entries, correlationId));

        foreach (var (partition, events) in publishing)
            WorkflowTriggers.Add(WebhookEventMap.Trigger(partition, events, correlationId));

        // What watching pages are told: one announcement per aggregate that raised anything, carrying the
        // version it is at after this commit. Noted here and handed to whoever commits, which announces them
        // once the rows are actually there — see EntityActivityMap for why events, not the change tracker,
        // decide what is announced.
        var announcedAt = DateTimeOffset.UtcNow;

        foreach (var (entity, row) in raised)
        {
            if (EntityActivityMap.For(entity, row, announcedAt) is { } activity)
                _activity.Add(activity);
        }

        // Cleared before the write so a retry of a failed SaveChanges cannot duplicate the entries;
        // the entries themselves are part of this transaction and roll back with it.
        foreach (var entity in raisedBy)
            entity.ClearDomainEvents();

        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (BreaksInstanceLease(error))
        {
            // Two pieces of work reached one instance at the same moment; the request checks first, so only a race gets
            // here.
            throw new OrchestratorDomainException(
                "Other work started at one of these instances at the same moment. Ask again when it has finished.");
        }
    }

    /// <summary>Whether a failed save broke the instance lease (ADR012), in Postgres's words or SQLite's.</summary>
    private static bool BreaksInstanceLease(DbUpdateException error) =>
        error.InnerException?.Message is { } message
        && (message.Contains(Configurations.Automation.GroupExecutionConfiguration.InstanceLeaseIndex, StringComparison.Ordinal)
            || message.Contains("GroupExecutions.InstanceId", StringComparison.Ordinal));

    /// <summary>The row as the tracker holds it, so the map can tell an arrival or a departure from a change.</summary>
    /// <remarks>
    /// "Was archived" asks <see cref="IArchivable.IsArchived"/> of the entity rebuilt from its original values, so the
    /// map uses the aggregate's own definition rather than a status column.
    /// </remarks>
    private static EntityActivityMap.TrackedRow TrackedRowOf(EntityEntry<Entity> entry) =>
        new(
            Added: entry.State == EntityState.Added,
            Deleted: entry.State == EntityState.Deleted,
            WasArchived: entry.Entity is IArchivable now
                         && (entry.State == EntityState.Modified
                             ? entry.OriginalValues.ToObject() is IArchivable before && before.IsArchived
                             : now.IsArchived));

    private readonly List<EntityActivity> _activity = [];

    private readonly HashSet<Guid> _inboxes = [];

    /// <inheritdoc />
    public IReadOnlyCollection<Guid> DrainInboxes()
    {
        if (_inboxes.Count == 0)
            return [];

        var drained = _inboxes.ToArray();
        _inboxes.Clear();

        return drained;
    }

    /// <inheritdoc />
    public IReadOnlyList<EntityActivity> DrainActivity()
    {
        if (_activity.Count == 0)
            return [];

        var drained = _activity.ToArray();
        _activity.Clear();

        return drained;
    }

    // ── The concurrency token a caller read (see ADR008) ──

    private (Guid Id, long ConcurrencyToken)? _expected;
    private bool _compared;

    /// <inheritdoc />
    bool IExpectedConcurrencyToken.Compared => _compared;

    /// <inheritdoc />
    IDisposable IExpectedConcurrencyToken.Expect(Guid id, long concurrencyToken)
    {
        // Loaded already — by a policy facts resolver, ahead of the handler — so the tracker will not report it again.
        // Its original value, because that is the token it was read at; the current one may be mid-edit.
        var loaded = ChangeTracker.Entries<Entity>()
            .FirstOrDefault(entry => entry.Entity.Id == id && entry.Entity is IAuditableEntity);

        if (loaded is not null)
            EnsureCurrent(id, concurrencyToken, (long)loaded.Property(nameof(IAuditableEntity.ConcurrencyToken)).OriginalValue!);

        _expected = (id, concurrencyToken);
        _compared = loaded is not null;
        ChangeTracker.Tracked += CompareOnLoad;

        return new ExpectedConcurrencyTokenHold(this);
    }

    /// <summary>
    /// Compares the aggregate as it arrives from the store, which is the state the handler is about to edit.
    /// </summary>
    /// <remarks>
    /// The tracker's event rather than an interceptor: an interceptor is never found under this host's database
    /// registration (see <see cref="IEntityActivitySource"/>), and the event needs no registration.
    /// </remarks>
    private void CompareOnLoad(object? sender, EntityTrackedEventArgs tracked)
    {
        if (_expected is not { } expected || tracked.Entry.Entity is not Entity entity || entity.Id != expected.Id)
            return;

        if (entity is not IAuditableEntity auditable)
            return;

        _compared = true;
        EnsureCurrent(expected.Id, expected.ConcurrencyToken, auditable.ConcurrencyToken);
    }

    private static void EnsureCurrent(Guid id, long expected, long loaded)
    {
        if (loaded != expected)
            throw new StaleConcurrencyTokenException(id, expected, loaded);
    }

    private sealed class ExpectedConcurrencyTokenHold(OrchestratorDbContext context) : IDisposable
    {
        public void Dispose()
        {
            context.ChangeTracker.Tracked -= context.CompareOnLoad;
            context._expected = null;
        }
    }

    /// <summary>The ambient trace id, so an audit entry can be joined to the request that produced it.</summary>
    /// <remarks>
    /// The trace id rather than the span id, because an audit entry is a fact about the request, and the trace id
    /// crosses process boundaries, so a change made by a Temporal activity links back to what started the workflow.
    /// Null when nothing is listening, so no entry names a trace that no collector saw.
    /// </remarks>
    private static string? ResolveCorrelationId() => Activity.Current?.TraceId.ToHexString();

    // ── Who an entry names (see ADR003) ──

    private Guid? _actingAs;
    private Guid? _actingAccount;

    /// <inheritdoc />
    IDisposable IAuditActor.ActingAs(Guid? principalId, Guid? actingAccountId)
    {
        var hold = new ActingAsHold(this, _actingAs, _actingAccount);
        (_actingAs, _actingAccount) = (principalId, actingAccountId);
        return hold;
    }

    private sealed class ActingAsHold(OrchestratorDbContext context, Guid? principal, Guid? account) : IDisposable
    {
        public void Dispose() => (context._actingAs, context._actingAccount) = (principal, account);
    }

    /// <summary>
    /// Who an entry names when no request says: the entity's own audit fields. This covers seeding and anything else
    /// that commits outside the pipeline. A request names its own principal (<see cref="IAuditActor"/>).
    /// </summary>
    private static Guid? ResolveActorId(Entity entity) => entity switch
    {
        IAuditableEntity auditable => auditable.LastModifiedById ?? auditable.CreatedById,
        _ => null
    };

    /// <summary>
    /// What the entity is called after this commit, frozen into each entry it raised. So the audit log names a
    /// component after it is renamed, and a target after it is gone.
    /// </summary>
    /// <remarks>
    /// The aggregate's name rather than the event's: most events carry no name. An event carries one only where the
    /// aggregate has none to give (<see cref="IDomainEvent.EntityName"/>).
    /// </remarks>
    private static string? NameOf(Entity entity) => entity switch
    {
        IHasQualifiedName named => named.Name.ToString(),
        Principal principal => principal.Name,
        Group group => group.Name,
        Role role => role.Name,
        _ => null
    };
}
