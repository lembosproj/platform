---
name: change-domain-model
description: >-
  Change the Orchestrator's domain model — add or change an aggregate method, invariant, field,
  value object, domain event, or a whole aggregate — and carry the change through EF configuration,
  the migration, seeding, tests and the domain docs. Use when touching
  src/Orchestrator/Lembos.Orchestrator.Domain, when a feature needs a new rule or state on an aggregate, or when
  asked to add an entity to Catalog, Infrastructure, Delivery, Governance, Organization or Automation.
---

# Change the domain model

The domain is the reference implementation of this codebase's style (`docs/code-conventions.md`).
Before editing, read the module's `docs/domain/<module>/` pages and, for anything structural, ADR003
(building blocks) and ADR004 (versioned entities). Delivery changes also need ADR005; authorization
changes ADR006.

## Shape of an aggregate method

Follow the existing methods — `src/Orchestrator/Lembos.Orchestrator.Domain/Aggregates/Catalog/Apis/Api.cs` is typical:

```csharp
public void ChangeLifecycle(LifecycleStage newLifecycle, Guid modifiedByUserId)
{
    RequireActor(modifiedByUserId);

    if (newLifecycle is null)
        throw new OrchestratorDomainException("Lifecycle cannot be empty.");
    if (Lifecycle == newLifecycle)
        return;                                   // already in that state: no event, no Touch

    var oldLifecycle = Lifecycle;
    Lifecycle = newLifecycle;
    Touch(modifiedByUserId);                      // bumps ConcurrencyToken and the audit stamp

    RaiseDomainEvent(new ApiLifecycleChangedDomainEvent(Id, oldLifecycle.Value, newLifecycle.Value));
}
```

- Invariants throw `OrchestratorDomainException` with a message written for a caller — it reaches the
  Portal verbatim (ADR017). Name the value that failed.
- **Same state → return silently.** This is what makes the commands idempotent under Temporal
  redelivery (ADR008). Asking for a transition that was never possible still throws.
- Setters are `private set`; state changes only through methods. Collections are exposed read-only.
- Cross-module references are `EntityRef` / ids, never navigations (`docs/domain/README.md`).
- Versioned content (ADR004): the logical entity plus immutable revisions; a published revision is
  never edited — draft, publish, withdraw.
- No framework dependencies in Domain. Closed sets shared with other services live in `Lembos.Core`.

## Domain events

Declared beside the aggregate in `<Aggregate>DomainEvents.cs`:

```csharp
public record ApiTypeChangedDomainEvent(Guid EntityId, string OldType, string NewType) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Api;
    public string EventName => "api-type-changed";
}
```

- Every event becomes an `AuditLog` entry in `OrchestratorDbContext.SaveChangesAsync` — no handler.
- Payloads carry primitives (strings, ids), old and new values. `EventName` is kebab-case and stable.
- If the event obliges work in another service, add an arm to `WorkflowTriggerMap.For`
  (`src/Orchestrator/Lembos.Orchestrator.Application/Automation/Triggers/WorkflowTriggerMap.cs`) and a case in
  `WorkflowTriggerMapTests`. Delivery events are listed in `docs/domain/delivery/domain-events.md`.

## Persistence

1. **EF configuration** — `src/Orchestrator/Lembos.Orchestrator.Infrastructure/Persistence/Configurations/<Module>/<Type>Configuration.cs`.
   Picked up by `ApplyConfigurationsFromAssembly`. Value objects are owned types or converted
   columns (`Persistence/Converters/`); converters re-assert invariants on read.
2. **New aggregate** — add the `DbSet<T>` to `OrchestratorDbContext`, an `I<Aggregate>Repository`
   in Domain (extending the `I<Aggregate>Reader` if queries need to ask it), the `internal sealed`
   repository in `Infrastructure/Repositories/<Module>/`, and both registrations in
   `Infrastructure/DependencyInjection.cs`.
3. **Migration** — add one for the change with the `ef-migrations` skill. Never edit an existing
   migration; data that changes shape is moved in the new one.
4. **Sample data** — if the Portal or integration tests should see it, extend
   `Infrastructure/Persistence/Seeding/Northwind.cs` (through aggregate methods, not rows).

## Tests

- `tests/Orchestrator/Lembos.Orchestrator.Domain.Tests/Aggregates/<Module>/<Aggregate>Tests.cs` — MSTest,
  `// Given` / `// When` / `// Then`, names like `Method_Condition_Outcome`. Cover: the happy path and
  its event payload, each invariant's refusal, and the same-state no-op (no event, token unchanged).
- Mapping round trip in `tests/Orchestrator/Lembos.Orchestrator.Application.Tests/Repositories/<Module>RepositoryTests.cs`
  — SQLite catches what EF's InMemory provider would accept. Read back through `NewContext()`.

## Docs — same change

Update `docs/domain/<module>/`:

| Changed                    | Page                                   |
|----------------------------|----------------------------------------|
| Field, reference, new type | `structural-model.md`                  |
| Create / version / retire  | `lifecycle.md`                         |
| Method or invariant        | `behaviors.md`                         |
| Delivery event             | `delivery/domain-events.md`            |
| Permission                 | `organization/permission-reference.md` |

If the change alters *why* the model is shaped as it is, rewrite the governing ADR in place
(`architecture-docs` skill). If it implements part of a LEP, remove that LEP section and move the
decision into an ADR.

## Then

Expose it with `add-operation`, and finish with `ci-check`.
